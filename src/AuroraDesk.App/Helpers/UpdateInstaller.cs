using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using AuroraDesk.Core.Services;
using MessageBox = System.Windows.MessageBox;

namespace AuroraDesk.App.Helpers;

internal static class UpdateInstaller
{
    internal const string HelperName = "AuroraDesk.Update.exe";
    internal const string StagePrefix = ".auroradesk-update-";
    private const string ApplyArgument = "--apply-auroradesk-update";
    private const string CleanupArgument = "--cleanup-auroradesk-update";
    private const string BackupName = "AuroraDesk.previous.exe";
    private const string ReadyName = "update.ready";

    public static void Start(string staging, Version version)
    {
        using var current = Process.GetCurrentProcess();
        string helper = Path.Combine(staging, HelperName);
        File.Copy(Environment.ProcessPath!, helper);
        using var process = StartProcess(helper, staging, ApplyArgument,
            current.Id.ToString(CultureInfo.InvariantCulture),
            current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
            ReleaseVersion.Display(version));
    }

    public static bool TryApply(string[] args)
    {
        if (args.Length == 0 || args[0] != ApplyArgument) return false;
        string? helperPath = Environment.ProcessPath;
        string? staging = Path.GetDirectoryName(helperPath);
        string? directory = Path.GetDirectoryName(staging);
        if (!string.Equals(Path.GetFileName(helperPath), HelperName, StringComparison.OrdinalIgnoreCase) ||
            staging == null || directory == null || !IsStagingDirectory(staging) || args.Length != 4 ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) || parentId <= 0 ||
            !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long parentStart) ||
            ReleaseVersion.Parse(args[3]) is not Version version || version <= GitHubUpdateService.InstalledVersion)
            return true;

        Apply(directory, staging, parentId, parentStart, version);
        return true;
    }

    private static void Apply(string directory, string staging, int parentId, long parentStart, Version version)
    {
        string installed = Path.Combine(directory, GitHubUpdateService.ExecutableName);
        string staged = Path.Combine(staging, GitHubUpdateService.ExecutableName);
        string stagedTap = Path.Combine(staging, GitHubUpdateService.TapName);
        string backup = Path.Combine(staging, BackupName);
        string ready = Path.Combine(staging, ReadyName);
        string tap = Path.Combine(directory, $"AuroraDesk.TaskbarTap.{ReleaseVersion.Display(version)}.dll");
        bool exited = false;
        bool replaced = false;
        Process? updated = null;
        try
        {
            WaitForParent(parentId, parentStart, installed);
            exited = true;
            File.Copy(stagedTap, tap, overwrite: true);
            File.Replace(staged, installed, backup);
            replaced = true;

            updated = StartProcess(installed, directory, CleanupArgument, Path.GetFileName(staging),
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            for (int attempt = 0; ; attempt++)
            {
                if (updated.WaitForExit(250) || attempt >= 119)
                    throw new IOException("新版未能正常启动。");
                if (File.Exists(ready)) break;
            }
            TryDelete(backup);
            TryDelete(stagedTap);
            TryDelete(ready);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            try
            {
                if (replaced)
                {
                    if (updated is { HasExited: false })
                    {
                        updated.Kill();
                        if (!updated.WaitForExit(5000)) throw new IOException("新版没有退出。");
                    }
                    File.Replace(backup, installed, null);
                }
                if (exited) StartProcess(installed, directory).Dispose();
                TryDelete(ready);
                TryDelete(staged);
                TryDelete(stagedTap);
                MessageBox.Show("更新未完成，原版本已保留。\n" + error.Message, "AuroraDesk 更新", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception)
            {
                MessageBox.Show($"更新失败，无法自动恢复。\n更新目录：{staging}\n{rollbackError.Message}",
                    "AuroraDesk 更新", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally { updated?.Dispose(); }
    }

    private static void WaitForParent(int parentId, long parentStart, string installed)
    {
        Process parent;
        try { parent = Process.GetProcessById(parentId); }
        catch (ArgumentException) { return; }
        using (parent)
        {
            if (parent.HasExited || parent.StartTime.ToUniversalTime().Ticks != parentStart) return;
            if (!string.Equals(parent.MainModule?.FileName, installed, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("找不到正在更新的 AuroraDesk 进程。");
            if (!parent.WaitForExit(30000)) throw new IOException("旧版没有退出，请稍后重试。");
        }
    }

    public static void SignalReadyAndCleanUp(string[] args)
    {
        if (args.Length != 3 || args[0] != CleanupArgument || args[1] != Path.GetFileName(args[1]) ||
            !int.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out int helperId)) return;
        string staging = Path.Combine(AppContext.BaseDirectory, args[1]);
        if (!IsStagingDirectory(staging)) return;

        try { File.WriteAllText(Path.Combine(staging, ReadyName), string.Empty); }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }

        _ = Task.Run(() =>
        {
            try
            {
                using var helper = Process.GetProcessById(helperId);
                if (!helper.WaitForExit(35000)) return;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }

            if (!IsStagingDirectory(staging) || File.Exists(Path.Combine(staging, BackupName))) return;
            TryDelete(Path.Combine(staging, HelperName));
            try { Directory.Delete(staging); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        });
    }

    private static bool IsStagingDirectory(string path)
    {
        string name = Path.GetFileName(path);
        if (!name.StartsWith(StagePrefix, StringComparison.Ordinal) || !Guid.TryParseExact(name[StagePrefix.Length..], "N", out _)) return false;
        try { return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static Process StartProcess(string path, string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(path) { WorkingDirectory = workingDirectory, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden };
        foreach (string argument in arguments) startInfo.ArgumentList.Add(argument);
        return Process.Start(startInfo) ?? throw new InvalidOperationException("无法启动 AuroraDesk。");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
