using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using AuroraDesk.Core.Models;
using AuroraDesk.Core.Services;
using AuroraDesk.Native;
using Microsoft.Win32;

namespace AuroraDesk.App.Helpers;

public sealed class AppController
{
    public string BaseDir { get; }
    public string DataDir { get; }
    public string IconCacheDir { get; }
    public string BackupDir { get; }

    public ConfigService ConfigService { get; }
    public UsageStatsService UsageStats { get; }
    public ClassifierService Classifier { get; }
    public SearchService Search { get; }
    public DiskFileIndexService DiskIndex { get; }
    public BackupRestoreService BackupRestore { get; }
    public DesktopCategoryIndex DesktopCategories { get; }

    public AppConfig Config => ConfigService.Current;
    public bool SearchHotkeyRegistered { get; set; } = true;
    public string ActiveSearchHotkey { get; set; } = "Alt+Space";

    public event Action? ConfigChanged;
    public event Action? DesktopItemsChanged;
    public event Action<string>? StatusNotice;
    public event Action<double?>? StorageAppearanceChanged;
    public event Action<string, string, bool>? OpenDrawerRequested;
    public event Action<string>? CloseDrawerIfMatchesRequested;
    public event Action? OpenSettingsRequested;
    public event Action? OpenSearchRequested;
    public event Action? ThemeLayoutRequested;

    private FileSystemWatcher? _desktopWatcher;
    private FileSystemWatcher? _publicDesktopWatcher;
    private FileSystemWatcher? _hubWatcher;
    private System.Threading.Timer? _watcherDebounce;
    private System.Threading.Timer? _hubDebounce;
    private System.Threading.Timer? _retryTimer;
    private int _retryAttempts;
    private readonly string _desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    private readonly string _publicDesktopPath = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

    public AppController()
    {
        BaseDir = AppContext.BaseDirectory;
        DataDir = Path.Combine(BaseDir, "Data");
        IconCacheDir = Path.Combine(DataDir, "Icons");
        BackupDir = Path.Combine(BaseDir, "Backup");

        string configDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AuroraDesk");
        ConfigService = new ConfigService(configDir, DataDir);
        UsageStats = new UsageStatsService(DataDir);
        Classifier = new ClassifierService();
        DesktopCategories = new DesktopCategoryIndex(_desktopPath, Classifier, _publicDesktopPath);
        DiskIndex = new DiskFileIndexService(DataDir);
        Search = new SearchService();
        Search.AttachDiskIndex(DiskIndex);
        BackupRestore = new BackupRestoreService(BackupDir);

        ConfigService.EnsureCategoryFolders();
        ExtractSystemIconsAsync();
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            DesktopCategories.Refresh(Config);
            Search.RebuildIndex(Config, DesktopCategories);
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => DesktopItemsChanged?.Invoke()));
        });
        DiskIndex.StartBackgroundIndexing();
    }

    private void ExtractSystemIconsAsync()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            string userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string downloads = Path.Combine(userHome, "Downloads");
            ShellIconHelper.GetOrCacheIconPng("shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", IconCacheDir, "sys_pc.png");
            ShellIconHelper.GetOrCacheIconPng("shell:::{645FF040-5081-101B-9F08-00AA002F954E}", IconCacheDir, "sys_trash.png");
            ShellIconHelper.GetOrCacheIconPng(userHome, IconCacheDir, "sys_home.png");
            ShellIconHelper.GetOrCacheIconPng(downloads, IconCacheDir, "sys_down.png");
            ShellIconHelper.GetOrCacheIconPng(@"C:\Windows\System32\SystemSettingsAdminFlows.exe", IconCacheDir, "sys_settings.png");
            ShellIconHelper.GetOrCacheIconPng(@"C:\Windows\System32\Taskmgr.exe", IconCacheDir, "sys_taskmgr.png");
        });
    }

    public void RequestDrawer(string folderPath, string title, bool toggle = false) => OpenDrawerRequested?.Invoke(folderPath, title, toggle);
    public void RequestCloseDrawerIfMatches(string folderPath) => CloseDrawerIfMatchesRequested?.Invoke(folderPath);
    public void RequestSettings() => OpenSettingsRequested?.Invoke();
    public void RequestSearch() => OpenSearchRequested?.Invoke();
    public void RequestThemeLayout() => ThemeLayoutRequested?.Invoke();

    public void ApplyThemePreset(string themeId, bool applyRecommendedLayout)
    {
        var preset = ThemeCatalog.GetById(themeId);
        Config.ThemeId = preset.Id;
        Config.AccentColorHex = preset.DefaultAccentHex;
        Config.GlassOpacity = preset.DefaultGlassOpacity;
        NotifyConfigUpdated();
        if (applyRecommendedLayout)
        {
            RequestThemeLayout();
        }
    }

    public void NotifyConfigUpdated()
    {
        ConfigService.EnsureCategoryFolders();
        ConfigService.Save();
        ApplyAutostart(Config.AutoStart);
        UpdateDesktopWatcher();
        RefreshDesktopIndex();
        ConfigChanged?.Invoke();
    }

    private void RefreshDesktopIndex()
    {
        DesktopCategories.Refresh(Config);
        _ = System.Threading.Tasks.Task.Run(() => Search.RebuildIndex(Config, DesktopCategories));
    }

    public void NotifyFilesChanged()
    {
        RefreshDesktopIndex();
        DesktopItemsChanged?.Invoke();
    }

    public void PostStatusNotice(string message)
    {
        if (!string.IsNullOrWhiteSpace(message)) StatusNotice?.Invoke(message);
    }

    public bool MoveItemToCategory(string itemPath, string targetFolderName, out string statusMessage)
    {
        statusMessage = "";
        if (string.IsNullOrWhiteSpace(itemPath) || string.IsNullOrWhiteSpace(targetFolderName))
            return false;

        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(itemPath));
        bool isVirtual = DesktopCategories.IsVirtualEntry(normalized);

        if (isVirtual || Config.KeepDesktopFilesInPlace)
        {
            DesktopCategoryIndex.SetCategoryOverride(Config, normalized, targetFolderName);
            ClassifierService.LearnFromManualMove(Config, normalized, targetFolderName);
            ConfigService.Save();
            NotifyFilesChanged();
            string catTitle = Config.Categories.Find(c => string.Equals(c.FolderName, targetFolderName, StringComparison.OrdinalIgnoreCase))?.Title ?? targetFolderName;
            statusMessage = $"已归类到「{catTitle}」";
            PostStatusNotice(statusMessage);
            return true;
        }

        string destDir = Path.Combine(Config.DesktopHubPath, targetFolderName);
        try
        {
            if (!Directory.Exists(destDir)) Directory.CreateDirectory(destDir);
            string name = Path.GetFileName(normalized);
            string dst = Path.Combine(destDir, name);
            if (string.Equals(normalized, dst, StringComparison.OrdinalIgnoreCase)) return false;

            if (File.Exists(dst) || Directory.Exists(dst))
            {
                bool isDir = Directory.Exists(normalized);
                string stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
                string ext = isDir ? "" : Path.GetExtension(name);
                for (int suffix = 2; File.Exists(dst) || Directory.Exists(dst); suffix++)
                    dst = Path.Combine(destDir, $"{stem} ({suffix}){ext}");
            }

            bool movingDir = Directory.Exists(normalized);
            if (movingDir) Directory.Move(normalized, dst);
            else if (File.Exists(normalized)) File.Move(normalized, dst);
            else return false;

            UsageStats.UpdateItemPath(normalized, dst);
            if (movingDir) UsageStats.UpdateFolderPrefix(normalized, dst);
            ClassifierService.LearnFromManualMove(Config, dst, targetFolderName);
            ConfigService.Save();
            NotifyFilesChanged();
            string catTitle = Config.Categories.Find(c => string.Equals(c.FolderName, targetFolderName, StringComparison.OrdinalIgnoreCase))?.Title ?? targetFolderName;
            statusMessage = $"已移动到「{catTitle}」";
            PostStatusNotice(statusMessage);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            statusMessage = "移动失败，文件可能正被占用。";
            return false;
        }
    }

    public void HideDesktopItem(string itemPath)
    {
        DesktopCategoryIndex.HideItem(Config, itemPath);
        ConfigService.Save();
        NotifyFilesChanged();
        PostStatusNotice("已从收纳盒隐藏（原件未删除）");
    }

    public void SaveStorageAppearance()
    {
        ConfigService.Save();
        StorageAppearanceChanged?.Invoke(null);
    }

    public void PreviewStorageOpacity(double opacity) => StorageAppearanceChanged?.Invoke(opacity);

    public void LaunchTarget(string path, bool asAdmin = false, bool trackUsage = true)
    {
        if (string.IsNullOrWhiteSpace(path)) return;

        if (path == "auroradesk://settings") { RequestSettings(); return; }
        if (path == "auroradesk://tidy") { RunTidyDesktop(showNotice: true); return; }
        if (path.StartsWith("calc://", StringComparison.Ordinal))
        {
            string val = path["calc://".Length..];
            System.Windows.Clipboard.SetText(val);
            return;
        }

        if (Directory.Exists(path))
        {
            if (path.StartsWith(Config.DesktopHubPath, StringComparison.OrdinalIgnoreCase))
            {
                string title = Path.GetFileName(path.TrimEnd('\\'));
                RequestDrawer(path, title);
                return;
            }
            OpenInExplorer(path);
            return;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            };
            if (!path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase) &&
                !path.StartsWith("ms-settings:", StringComparison.OrdinalIgnoreCase))
            {
                psi.WorkingDirectory = Path.GetDirectoryName(path) ?? "";
            }
            if (asAdmin) psi.Verb = "runas";
            Process.Start(psi);

            if (trackUsage && File.Exists(path))
            {
                ShellIconHelper.GetOrCacheIconPng(path, IconCacheDir);
                UsageStats.RecordLaunch(path);
            }
        }
        catch { }
    }

    public static void OpenInExplorer(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
            else if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
        }
        catch { }
    }

    public int RunTidyDesktop(bool showNotice)
    {
        bool keepInPlace = Config.KeepDesktopFilesInPlace;
        var result = keepInPlace
            ? new TidyResult(0, 0)
            : BackupRestore.TidyDesktopDetailed(Config, Classifier, includePublicDesktop: false, onMoved: (src, dst) =>
            {
                UsageStats.UpdateItemPath(src, dst);
                if (Directory.Exists(dst)) UsageStats.UpdateFolderPrefix(src, dst);
            });

        RefreshDesktopIndex();
        DesktopItemsChanged?.Invoke();

        if (!keepInPlace && result.SkippedLockedCount > 0)
        {
            ScheduleLockedRetry();
        }
        else
        {
            _retryAttempts = 0;
        }

        int count = keepInPlace ? DesktopCategories.Count : result.MovedCount;
        string message = keepInPlace
            ? $"已刷新 {count} 个桌面项目分类"
            : result.MovedCount > 0
                ? (result.SkippedLockedCount > 0
                    ? $"已归档 {result.MovedCount} 项，{result.SkippedLockedCount} 项正在写入将稍后重试"
                    : $"已智能归档 {result.MovedCount} 个桌面新文件")
                : (result.SkippedLockedCount > 0
                    ? $"有 {result.SkippedLockedCount} 项文件正被占用，稍后将自动重试"
                    : "桌面已整洁，没有待整理的新文件");

        if (showNotice)
        {
            PostStatusNotice(message);
        }
        return count;
    }

    private void ScheduleLockedRetry()
    {
        if (_retryAttempts >= 3) return;
        int delayMs = _retryAttempts switch
        {
            0 => 5000,
            1 => 12000,
            _ => 25000
        };
        _retryAttempts++;
        _retryTimer ??= new System.Threading.Timer(_ =>
        {
            _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!Config.KeepDesktopFilesInPlace && Config.AutoTidyDesktop)
                    RunTidyDesktop(showNotice: false);
            }));
        }, null, delayMs, Timeout.Infinite);
        _retryTimer.Change(delayMs, Timeout.Infinite);
    }

    public void ApplyAutostart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
            if (key == null) return;
            string? exe = Environment.ProcessPath;
            string? existing = key.GetValue("AuroraDesk") as string;
            if (enable && !string.IsNullOrEmpty(exe))
            {
                string desired = $"\"{exe}\"";
                if (!string.Equals(existing, desired, StringComparison.OrdinalIgnoreCase))
                {
                    key.SetValue("AuroraDesk", desired);
                }
            }
            else if (existing != null)
            {
                key.DeleteValue("AuroraDesk", false);
            }
        }
        catch { }
    }

    public void UpdateDesktopWatcher()
    {
        _desktopWatcher?.Dispose();
        _desktopWatcher = null;
        _publicDesktopWatcher?.Dispose();
        _publicDesktopWatcher = null;
        _hubWatcher?.Dispose();
        _hubWatcher = null;
        _watcherDebounce?.Change(Timeout.Infinite, Timeout.Infinite);
        _hubDebounce?.Change(Timeout.Infinite, Timeout.Infinite);

        if ((Config.AutoTidyDesktop || Config.KeepDesktopFilesInPlace) && Directory.Exists(_desktopPath))
        {
            _desktopWatcher = CreateSafeWatcher(_desktopPath, includeSubdirectories: false, ScheduleAutoTidy);
        }

        if (Config.IncludePublicDesktop &&
            !string.IsNullOrWhiteSpace(_publicDesktopPath) &&
            !string.Equals(_publicDesktopPath, _desktopPath, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(_publicDesktopPath))
        {
            _publicDesktopWatcher = CreateSafeWatcher(_publicDesktopPath, includeSubdirectories: false, ScheduleHubRefresh);
        }

        if (!string.IsNullOrWhiteSpace(Config.DesktopHubPath) && Directory.Exists(Config.DesktopHubPath))
        {
            _hubWatcher = CreateSafeWatcher(Config.DesktopHubPath, includeSubdirectories: true, ScheduleHubRefresh);
        }
    }

    private static FileSystemWatcher? CreateSafeWatcher(string path, bool includeSubdirectories, Action onChanged)
    {
        try
        {
            var watcher = new FileSystemWatcher(path)
            {
                IncludeSubdirectories = includeSubdirectories,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Attributes
            };
            watcher.Created += (_, _) => onChanged();
            watcher.Renamed += (_, _) => onChanged();
            watcher.Deleted += (_, _) => onChanged();
            watcher.Error += (_, _) => onChanged();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch
        {
            return null;
        }
    }

    private void ScheduleAutoTidy()
    {
        _watcherDebounce ??= new System.Threading.Timer(_ =>
        {
            _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (Config.KeepDesktopFilesInPlace || Config.AutoTidyDesktop) RunTidyDesktop(showNotice: false);
            }));
        }, null, 3500, Timeout.Infinite);
        _watcherDebounce.Change(3500, Timeout.Infinite);
    }

    private void ScheduleHubRefresh()
    {
        _hubDebounce ??= new System.Threading.Timer(_ =>
        {
            _ = System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(NotifyFilesChanged));
        }, null, 450, Timeout.Infinite);
        _hubDebounce.Change(450, Timeout.Infinite);
    }

    public void ShutdownCleanup()
    {
        _desktopWatcher?.Dispose();
        _publicDesktopWatcher?.Dispose();
        _hubWatcher?.Dispose();
        _watcherDebounce?.Dispose();
        _hubDebounce?.Dispose();
        _retryTimer?.Dispose();
        DiskIndex.Dispose();
        UsageStats.Flush();
        ConfigService.Save();
    }
}
