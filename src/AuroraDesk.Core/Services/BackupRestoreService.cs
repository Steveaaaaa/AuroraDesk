using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Models;

namespace AuroraDesk.Core.Services;

public sealed record TidyResult(int MovedCount, int SkippedLockedCount);

public sealed class BackupRestoreService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };
    private readonly string _historyPath;

    public BackupRestoreService(string backupDir)
    {
        if (!Directory.Exists(backupDir)) Directory.CreateDirectory(backupDir);
        _historyPath = Path.Combine(backupDir, "move_history.json");
    }

    public int TidyDesktop(AppConfig config, ClassifierService classifier, bool includePublicDesktop = false) =>
        TidyDesktopDetailed(config, classifier, includePublicDesktop).MovedCount;

    public TidyResult TidyDesktopDetailed(
        AppConfig config,
        ClassifierService classifier,
        bool includePublicDesktop = false,
        string? desktopOverride = null,
        Action<string, string>? onMoved = null)
    {
        if (config.KeepDesktopFilesInPlace) return new TidyResult(0, 0);

        var sources = new List<string> { desktopOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory) };
        if (includePublicDesktop) sources.Add(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory));

        string hubPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.DesktopHubPath));
        string appBasePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));

        var history = LoadHistory();
        int moved = 0;
        int skippedLocked = 0;

        foreach (var srcDir in sources)
        {
            if (!Directory.Exists(srcDir)) continue;
            string[] entries;
            try { entries = Directory.GetFileSystemEntries(srcDir); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }

            foreach (var entry in entries)
            {
                string normalizedEntry = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry));
                if (!CategoryEntryHelper.IsVisibleEntry(normalizedEntry)) continue;

                // Protect DesktopHub and AuroraDesk's own directory (or any parent containing them) from self-moving
                if (IsSameOrAncestor(normalizedEntry, hubPath) || IsSameOrAncestor(normalizedEntry, appBasePath))
                    continue;

                if (File.Exists(normalizedEntry) && !IsFileReadyForMove(normalizedEntry))
                {
                    skippedLocked++;
                    continue;
                }

                string name = Path.GetFileName(normalizedEntry);
                string catFolder = classifier.ClassifyItem(normalizedEntry, config);
                string destDir = Path.Combine(config.DesktopHubPath, catFolder);
                if (!Directory.Exists(destDir)) Directory.CreateDirectory(destDir);

                string destPath = Path.Combine(destDir, name);
                if (File.Exists(destPath) || Directory.Exists(destPath))
                {
                    string stem = Path.GetFileNameWithoutExtension(name);
                    string ext = Path.GetExtension(name);
                    destPath = Path.Combine(destDir, $"{stem}_{DateTime.Now:MMdd_HHmmss}{ext}");
                }

                try
                {
                    if (Directory.Exists(normalizedEntry)) Directory.Move(normalizedEntry, destPath);
                    else File.Move(normalizedEntry, destPath);

                    history.Add(new MoveHistoryItem
                    {
                        OriginalPath = normalizedEntry,
                        MovedToPath = destPath,
                        Timestamp = DateTime.Now.ToString("o")
                    });
                    onMoved?.Invoke(normalizedEntry, destPath);
                    moved++;
                }
                catch (IOException) { skippedLocked++; }
                catch (UnauthorizedAccessException) { skippedLocked++; }
            }
        }

        if (moved > 0) SaveHistory(history);
        return new TidyResult(moved, skippedLocked);
    }

    private static bool IsSameOrAncestor(string candidate, string protectedPath)
    {
        if (string.Equals(candidate, protectedPath, StringComparison.OrdinalIgnoreCase)) return true;
        return protectedPath.StartsWith(candidate + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFileReadyForMove(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    public int RestoreAll()
    {
        var history = LoadHistory();
        int restored = 0;
        var remaining = new List<MoveHistoryItem>();

        foreach (var item in history)
        {
            try
            {
                bool exists = File.Exists(item.MovedToPath) || Directory.Exists(item.MovedToPath);
                if (exists && !File.Exists(item.OriginalPath) && !Directory.Exists(item.OriginalPath))
                {
                    string? parent = Path.GetDirectoryName(item.OriginalPath);
                    if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent)) Directory.CreateDirectory(parent);

                    if (Directory.Exists(item.MovedToPath)) Directory.Move(item.MovedToPath, item.OriginalPath);
                    else File.Move(item.MovedToPath, item.OriginalPath);
                    restored++;
                }
                else if (exists)
                {
                    remaining.Add(item);
                }
            }
            catch
            {
                remaining.Add(item);
            }
        }

        SaveHistory(remaining);
        return restored;
    }

    private List<MoveHistoryItem> LoadHistory()
    {
        if (!File.Exists(_historyPath)) return [];
        try { return JsonSerializer.Deserialize<List<MoveHistoryItem>>(File.ReadAllText(_historyPath)) ?? []; }
        catch { return []; }
    }

    private void SaveHistory(List<MoveHistoryItem> history)
    {
        File.WriteAllText(_historyPath, JsonSerializer.Serialize(history, JsonOpts));
    }
}
