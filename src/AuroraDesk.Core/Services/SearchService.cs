using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Models;
using AuroraDesk.Native;

namespace AuroraDesk.Core.Services;

public sealed class SearchService
{
    private List<SearchResultItem> _index = [];
    private readonly object _lock = new();
    private DiskFileIndexService? _diskIndex;

    public void AttachDiskIndex(DiskFileIndexService diskIndex) => _diskIndex = diskIndex;
    public int DiskIndexedCount => _diskIndex?.IndexedCount ?? 0;
    public bool IsDiskScanning => _diskIndex?.IsScanning ?? false;
    public void TriggerDiskRebuild() => _diskIndex?.TriggerManualRebuild();

    public void RebuildIndex(AppConfig config, DesktopCategoryIndex? desktop = null)
    {
        var items = new List<SearchResultItem>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Index DesktopHub items (highest priority, including nested subfolders up to depth 2)
        if (Directory.Exists(config.DesktopHubPath))
        {
            foreach (var catDir in Directory.GetDirectories(config.DesktopHubPath))
            {
                string catLabel = Path.GetFileName(catDir);
                IndexDirectoryShallow(catDir, $"收纳箱 · {catLabel}", "HubItem", maxDepth: 2, items, seenPaths);
            }
        }

        if (desktop != null && desktop.Count > 0)
        {
            foreach (var category in config.Categories)
            {
                foreach (var path in desktop.GetEntries(Path.Combine(config.DesktopHubPath, category.FolderName)))
                {
                    if (!seenPaths.Add(path)) continue;
                    string name = UsageStatsService.CleanDisplayName(path);
                    string sourceLabel = desktop.IsPublicDesktopEntry(path) ? "公共桌面" : "桌面原件";
                    items.Add(new SearchResultItem
                    {
                        Title = name,
                        Subtitle = $"{sourceLabel} · {category.Title}",
                        TargetPath = path,
                        PinyinInitials = PinyinHelper.GetInitials(name),
                        Kind = Directory.Exists(path) ? "Folder" : "HubItem"
                    });
                }
            }
        }

        // 2. Index Start Menu shortcuts
        string[] startDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Programs),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms)
        ];
        foreach (var root in startDirs)
        {
            if (!Directory.Exists(root)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(root, "*.lnk", SearchOption.AllDirectories))
                {
                    string name = UsageStatsService.CleanDisplayName(file);
                    if (name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase) || name.Contains("卸载")) continue;
                    if (seenPaths.Add(file))
                    {
                        items.Add(new SearchResultItem
                        {
                            Title = name,
                            Subtitle = "开始菜单应用",
                            TargetPath = file,
                            PinyinInitials = PinyinHelper.GetInitials(name),
                            Kind = "App"
                        });
                    }
                }
            }
            catch { }
        }

        // 3. Built-in quick system commands
        (string title, string sub, string target)[] sysCommands =
        [
            ("此电脑", "系统入口", "shell:::{20D04FE0-3AEA-1069-A2D8-08002B30309D}"),
            ("回收站", "系统入口", "shell:::{645FF040-5081-101B-9F08-00AA002F954E}"),
            ("系统设置", "Windows 设置", "ms-settings:"),
            ("任务管理器", "系统工具", "taskmgr.exe"),
            ("控制面板", "系统工具", "control.exe"),
            ("计算器", "系统工具", "calc.exe"),
            ("命令行终端", "Windows Terminal / CMD", "cmd.exe"),
            ("AuroraDesk 设置中心", "打开美学配置", "auroradesk://settings"),
            ("整理桌面新文件", "一键归类桌面文件", "auroradesk://tidy")
        ];
        foreach (var (t, s, target) in sysCommands)
        {
            items.Add(new SearchResultItem
            {
                Title = t,
                Subtitle = s,
                TargetPath = target,
                PinyinInitials = PinyinHelper.GetInitials(t),
                Kind = "System"
            });
        }

        lock (_lock) { _index = items; }
    }

    private static void IndexDirectoryShallow(
        string rootDir,
        string subtitle,
        string fileKind,
        int maxDepth,
        List<SearchResultItem> items,
        HashSet<string> seenPaths)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));

        while (queue.Count > 0 && items.Count < 3500)
        {
            var (dir, depth) = queue.Dequeue();
            foreach (string entry in CategoryEntryHelper.EnumerateVisibleFolderEntries(dir))
            {
                if (!seenPaths.Add(entry)) continue;
                bool isDir = Directory.Exists(entry);
                string name = UsageStatsService.CleanDisplayName(entry);
                items.Add(new SearchResultItem
                {
                    Title = name,
                    Subtitle = subtitle,
                    TargetPath = entry,
                    PinyinInitials = PinyinHelper.GetInitials(name),
                    Kind = isDir ? "Folder" : fileKind
                });
                if (isDir && depth + 1 < maxDepth)
                {
                    queue.Enqueue((entry, depth + 1));
                }
            }
        }
    }

    public List<SearchResultItem> Query(string query, int limit = 10)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        string trimmed = query.Trim();

        // Explicit full-disk filter prefixes/operators go straight to the disk engine
        if (TryExtractFileOnlyPrefix(trimmed, out _) || IsAdvancedDiskSyntax(trimmed)) return [];

        var results = new List<SearchResultItem>();

        if (MathEvaluator.TryEvaluate(trimmed, out double calcVal))
        {
            string valStr = Math.Abs(calcVal - Math.Round(calcVal)) < 1e-10
                ? Math.Round(calcVal).ToString("0")
                : calcVal.ToString("0.######");
            results.Add(new SearchResultItem
            {
                Title = $"= {valStr}",
                Subtitle = $"计算结果（回车复制 {valStr} 到剪贴板）",
                TargetPath = $"calc://{valStr}",
                Kind = "Calc",
                Score = 200
            });
        }

        List<SearchResultItem> snapshot;
        lock (_lock) { snapshot = _index; }

        var tokens = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var matched = new List<SearchResultItem>();
        foreach (var item in snapshot)
        {
            int score = ScoreItemMultiTerm(tokens, item);
            if (score > 0)
            {
                if (item.Kind == "HubItem") score += 12;
                matched.Add(new SearchResultItem
                {
                    Title = item.Title,
                    Subtitle = item.Subtitle,
                    TargetPath = item.TargetPath,
                    PinyinInitials = item.PinyinInitials,
                    Kind = item.Kind,
                    Score = score
                });
            }
        }

        results.AddRange(matched.OrderByDescending(x => x.Score).ThenBy(x => x.Title.Length).Take(limit));
        return results;
    }

    /// <summary>
    /// Combines instant local index results with full-disk file results from Everything IPC / Windows Search Index.
    /// </summary>
    /// <summary>
    /// Combines instant local index results with standalone built-in full-disk index results
    /// (plus optional native Windows Search fallback if a file is outside scanned roots).
    /// </summary>
    public async Task<List<SearchResultItem>> QueryWithSystemFilesAsync(string query, int limit = 25, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        string trimmed = query.Trim();
        bool fileOnly = TryExtractFileOnlyPrefix(trimmed, out string fileQuery);
        bool advancedSyntax = IsAdvancedDiskSyntax(trimmed);
        string effectiveDiskQuery = fileOnly ? fileQuery : trimmed;

        var localResults = (fileOnly || advancedSyntax) ? [] : Query(trimmed, Math.Min(limit, 10));
        if (string.IsNullOrWhiteSpace(effectiveDiskQuery) || MathEvaluator.TryEvaluate(trimmed, out _))
            return localResults;

        var seen = new HashSet<string>(
            localResults.Select(x => x.TargetPath),
            StringComparer.OrdinalIgnoreCase);
        var merged = new List<SearchResultItem>(localResults);

        // 1. Standalone AuroraDesk full-disk index (C/D/E..., realtime, Everything syntax + Pinyin)
        if (_diskIndex != null)
        {
            var diskHits = await Task.Run(() => _diskIndex.Search(effectiveDiskQuery, Math.Max(limit * 2, 32)), ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested) return localResults;

            foreach (var hit in diskHits)
            {
                if (!seen.Add(hit.FullPath)) continue;
                string parentDir = Path.GetDirectoryName(hit.FullPath) ?? hit.FullPath;
                merged.Add(new SearchResultItem
                {
                    Title = hit.FileName,
                    Subtitle = CompactPath(parentDir),
                    TargetPath = hit.FullPath,
                    Kind = hit.IsFolder ? "Folder" : "File",
                    Score = hit.Score - 10
                });
            }
        }

        // 2. If built-in disk index returned fewer than requested and no advanced syntax is used, supplement via Windows Search
        if (!advancedSyntax && merged.Count < limit && !ct.IsCancellationRequested)
        {
            var systemHits = await FileSearchEngine.SearchAsync(effectiveDiskQuery, limit - merged.Count + 6, ct).ConfigureAwait(false);
            if (!ct.IsCancellationRequested && systemHits.Count > 0)
            {
                var tokens = effectiveDiskQuery.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                foreach (var hit in systemHits)
                {
                    if (!seen.Add(hit.FullPath)) continue;
                    string parentDir = Path.GetDirectoryName(hit.FullPath) ?? hit.FullPath;
                    merged.Add(new SearchResultItem
                    {
                        Title = hit.FileName,
                        Subtitle = CompactPath(parentDir),
                        TargetPath = hit.FullPath,
                        Kind = hit.IsFolder ? "Folder" : "File",
                        Score = ScoreSystemFileHit(tokens, hit) - 12
                    });
                }
            }
        }

        return merged
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Title.Length)
            .Take(limit)
            .ToList();
    }

    private static bool IsAdvancedDiskSyntax(string query) =>
        query.StartsWith("folder:", StringComparison.OrdinalIgnoreCase) ||
        query.StartsWith("dir:", StringComparison.OrdinalIgnoreCase) ||
        query.StartsWith("ext:", StringComparison.OrdinalIgnoreCase) ||
        query.StartsWith("path:", StringComparison.OrdinalIgnoreCase) ||
        query.Contains('|') ||
        query.Contains(" !") ||
        query.StartsWith('!');

    public static bool TryExtractFileOnlyPrefix(string query, out string innerQuery)
    {
        if (query.StartsWith("f:", StringComparison.OrdinalIgnoreCase))
        {
            innerQuery = query[2..].Trim();
            return true;
        }
        if (query.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            innerQuery = query[5..].Trim();
            return true;
        }
        innerQuery = query;
        return false;
    }

    private static int ScoreItemMultiTerm(string[] tokens, SearchResultItem item)
    {
        if (tokens.Length == 1)
        {
            string t = tokens[0].Trim('*');
            if (string.IsNullOrEmpty(t)) return 0;
            int direct = PinyinHelper.MatchScore(t, item.Title, item.PinyinInitials);
            if (direct > 0) return direct;
            if (t.StartsWith('.') && Path.GetExtension(item.TargetPath).Equals(t, StringComparison.OrdinalIgnoreCase))
                return 68;
            return 0;
        }

        int total = 0;
        string fileName = Path.GetFileName(item.TargetPath);
        string ext = Path.GetExtension(item.TargetPath);
        foreach (string raw in tokens)
        {
            string t = raw.Trim('*');
            if (string.IsNullOrEmpty(t)) continue;
            int s = PinyinHelper.MatchScore(t, item.Title, item.PinyinInitials);
            if (s == 0 && t.StartsWith('.') && ext.Equals(t, StringComparison.OrdinalIgnoreCase))
                s = 70;
            if (s == 0 && fileName.Contains(t, StringComparison.OrdinalIgnoreCase))
                s = 60;
            if (s == 0) return 0; // All terms must match (AND semantics)
            total += s;
        }
        return total / Math.Max(1, tokens.Length);
    }

    private static int ScoreSystemFileHit(string[] tokens, FileSearchHit hit)
    {
        int score = hit.IsFolder ? 62 : 66;
        string nameNoExt = Path.GetFileNameWithoutExtension(hit.FileName);

        if (tokens.Length == 1)
        {
            string t = tokens[0].Trim('*');
            if (string.Equals(nameNoExt, t, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(hit.FileName, t, StringComparison.OrdinalIgnoreCase))
                score += 24;
            else if (hit.FileName.StartsWith(t, StringComparison.OrdinalIgnoreCase))
                score += 14;
        }

        // Slightly boost user's Documents / Desktop / Downloads / project folders over deep system caches
        string lowerPath = hit.FullPath.ToLowerInvariant();
        if (lowerPath.Contains(@"\appdata\") || lowerPath.Contains(@"\windows\") ||
            lowerPath.Contains(@"\node_modules\") || lowerPath.Contains(@"\.git\"))
        {
            score -= 22;
        }
        return score;
    }

    private static string CompactPath(string dir)
    {
        if (dir.Length <= 54) return dir;
        return dir[..20] + "…" + dir[^30..];
    }
}
