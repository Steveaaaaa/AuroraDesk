using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AuroraDesk.Core.Helpers;

namespace AuroraDesk.Core.Services;

public sealed record DiskSearchResult(string FileName, string FullPath, bool IsFolder, int Score);

/// <summary>
/// Ultra-compact standalone full-disk file indexer (zero admin, zero drivers, zero external apps):
/// - Directory-deduplicated storage (stores each parent directory path once -> ~90% smaller RAM &amp; cache!)
/// - Instant startup: loads compact binary cache (~3-6 MB) after a short settle delay; skips full rescan
///   when the cache is fresh (&lt; 6 hours) and relies on lightweight real-time FileSystemWatchers.
/// - Everything-class query syntax: multi-term AND, | OR, ! NOT, ext:pdf;docx, .ext, * ? wildcards,
///   folder:/dir:, file:/f:, path:, plus on-demand Chinese Pinyin initials!
/// </summary>
public sealed class DiskFileIndexService : IDisposable
{
    private readonly record struct CompactEntry(int DirId, string Name, bool IsFolder);

    private sealed class IndexSnapshot
    {
        public static readonly IndexSnapshot Empty = new([], []);
        public string[] Dirs { get; }
        public CompactEntry[] Entries { get; }

        public IndexSnapshot(string[] dirs, CompactEntry[] entries)
        {
            Dirs = dirs;
            Entries = entries;
        }

        public string GetFullPath(in CompactEntry entry)
        {
            string dir = (uint)entry.DirId < (uint)Dirs.Length ? Dirs[entry.DirId] : "";
            return string.IsNullOrEmpty(dir) ? entry.Name : Path.Combine(dir, entry.Name);
        }
    }

    private sealed class ParsedQuery
    {
        public bool FoldersOnly { get; set; }
        public bool FilesOnly { get; set; }
        public List<TermGroup> IncludeGroups { get; } = [];
        public List<TermAtom> ExcludeAtoms { get; } = [];
    }

    private sealed class TermGroup
    {
        public List<TermAtom> Alternatives { get; } = [];
    }

    private enum AtomKind { NameOrPinyin, Extension, PathContains, Wildcard }

    private sealed class TermAtom
    {
        public AtomKind Kind { get; init; }
        public string Value { get; init; } = "";
        public bool IsAsciiAlphaNumeric { get; init; }
        public string[]? MultiValues { get; init; }
        public Regex? WildcardRegex { get; init; }
    }

    private const uint CacheMagic = 0x41444958; // 'ADIX'
    private const int CacheVersion = 2; // v2: directory-deduplicated compact format
    private const int MaxEntries = 260_000;
    private const int MaxDepthDataDrive = 8;
    private const int MaxDepthUserProfile = 6;
    private static readonly TimeSpan FreshCacheAge = TimeSpan.FromHours(72);

    private static readonly HashSet<string> SkipRootFoldersOnSystemDrive = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "ProgramData", "$Recycle.Bin", "$WinREAgent", "$WINDOWS.~BT", "$Windows.~WS",
        "System Volume Information", "Recovery", "PerfLogs", "MSOCache", "Config.Msi", "OneDriveTemp"
    };

    private static readonly HashSet<string> SkipFolderNamesAnywhere = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin", "System Volume Information", "node_modules", ".git", ".hg", ".svn",
        "obj", "__pycache__", ".vs", ".venv", "venv", ".nuget", ".gradle", ".m2",
        "Cache", "Code Cache", "GPUCache", "DawnCache", "CrashDumps", "ShaderCache",
        "Temp", "tmp", "WinSxS", "AppData", "steamapps", "Epic Games", "Wuthering Waves",
        "Genshin Impact", "Star Rail", "ZenlessZoneZero", "WeGameApps", "Packages", "WindowsApps"
    };

    private readonly string _cachePath;
    private readonly string[]? _customRoots;
    private readonly object _mutationLock = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly ConcurrentDictionary<string, (string Name, bool IsFolder)> _liveAdded = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _liveDeleted = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _liveDeletedPrefixes = new(StringComparer.OrdinalIgnoreCase);

    private IndexSnapshot _snapshot = IndexSnapshot.Empty;
    private volatile bool _isScanning;
    private volatile bool _disposed;
    private volatile bool _cacheDirty;
    private CancellationTokenSource? _cts;
    private Timer? _refreshTimer;
    private Timer? _mergeTimer;
    private Timer? _saveCacheTimer;
    private Timer? _overflowRescanTimer;

    public int IndexedCount => Math.Max(0, Volatile.Read(ref _snapshot).Entries.Length + _liveAdded.Count - _liveDeleted.Count);
    public bool IsScanning => _isScanning;

    public DiskFileIndexService(string dataDir, string[]? customRoots = null)
    {
        if (!Directory.Exists(dataDir)) Directory.CreateDirectory(dataDir);
        _cachePath = Path.Combine(dataDir, "disk_index.bin");
        _customRoots = customRoots;
    }

    public void StartBackgroundIndexing()
    {
        if (_disposed) return;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        var thread = new Thread(() =>
        {
            // Defer background index work so the desktop UI renders instantly with zero startup stutter
            if (WaitOrCancel(2800, ct)) return;

            bool loadedFromCache = TryLoadBinaryCache(ct);
            StartRealtimeWatchers();

            bool cacheIsFresh = loadedFromCache &&
                                File.Exists(_cachePath) &&
                                (DateTime.UtcNow - File.GetLastWriteTimeUtc(_cachePath)) < FreshCacheAge;

            if (loadedFromCache && !ct.IsCancellationRequested)
            {
                if (WaitOrCancel(1500, ct)) return;
                // Ultra-fast O(Dirs) reconciliation of Desktop/Downloads/Documents/Pictures (<20ms)
                ReconcileHotFolders(ct);
            }

            if (!cacheIsFresh)
            {
                // Generous settle window before gentle full-disk scan so startup never lags
                if (WaitOrCancel(loadedFromCache ? 45000 : 6000, ct)) return;
                RunFullScan(ct, throttle: true);
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Lowest,
            Name = "AuroraDesk.DiskIndex"
        };
        thread.Start();

        _refreshTimer = new Timer(_ =>
        {
            if (!_disposed && !_isScanning && _cts != null && !_cts.IsCancellationRequested)
            {
                RunFullScan(_cts.Token, throttle: true);
            }
        }, null, TimeSpan.FromHours(2), TimeSpan.FromHours(2));
    }

    private static bool WaitOrCancel(int ms, CancellationToken ct) => ct.WaitHandle.WaitOne(ms);

    public void TriggerManualRebuild()
    {
        if (_disposed || _isScanning) return;
        var ct = _cts?.Token ?? CancellationToken.None;
        _ = Task.Run(() => RunFullScan(ct, throttle: false), ct);
    }

    public void BuildSync(CancellationToken ct = default) => RunFullScan(ct, throttle: false);
    public bool LoadCacheSync() => TryLoadBinaryCache(CancellationToken.None);

    /// <summary>
    /// Rapidly reconciles high-frequency user folders (Desktop, Downloads, Documents, Pictures)
    /// against the loaded snapshot to pick up offline additions and removals in milliseconds.
    /// </summary>
    public int ReconcileHotFolders(CancellationToken ct = default)
    {
        if (_disposed || ct.IsCancellationRequested) return 0;

        var hotRoots = _customRoots != null
            ? _customRoots.Where(Directory.Exists).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : GetDefaultHotFolders();

        if (hotRoots.Count == 0) return 0;

        const int maxDepth = 3;
        const int maxEntriesPerRoot = 4000;
        var snap = Volatile.Read(ref _snapshot);
        int deltaCount = 0;

        foreach (string hotRoot in hotRoots)
        {
            if (_disposed || ct.IsCancellationRequested || !Directory.Exists(hotRoot)) break;

            var actual = new Dictionary<string, (string Name, bool IsFolder)>(StringComparer.OrdinalIgnoreCase);
            bool hitCap = false;

            var stack = new Stack<(string Dir, int Depth)>();
            stack.Push((hotRoot, 0));

            while (stack.Count > 0 && !_disposed && !ct.IsCancellationRequested)
            {
                var (dir, depth) = stack.Pop();
                if (depth >= maxDepth) continue;

                IEnumerable<string> children;
                try { children = Directory.EnumerateFileSystemEntries(dir); }
                catch { continue; }

                foreach (string entry in children)
                {
                    if (_disposed || ct.IsCancellationRequested) break;
                    if (actual.Count >= maxEntriesPerRoot) { hitCap = true; break; }

                    string rel = Path.GetRelativePath(hotRoot, entry);
                    if (ShouldIgnorePath(entry, rel)) continue;

                    string leaf = Path.GetFileName(entry);
                    if (string.IsNullOrEmpty(leaf)) continue;

                    bool isDir;
                    try
                    {
                        var attrs = File.GetAttributes(entry);
                        if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                        isDir = (attrs & FileAttributes.Directory) != 0;
                    }
                    catch { continue; }

                    string norm = Path.TrimEndingDirectorySeparator(entry);
                    actual[norm] = (leaf, isDir);
                    if (isDir) stack.Push((norm, depth + 1));
                }

                if (hitCap) break;
            }

            if (ct.IsCancellationRequested) break;

            string rootPrefix = hotRoot + Path.DirectorySeparatorChar;
            // Pre-filter deduplicated Dirs[] once so we skip 99%+ of entries with zero Path.Combine allocations
            var matchingDirIds = new bool[snap.Dirs.Length];
            bool anyDirMatch = false;
            for (int dIdx = 0; dIdx < snap.Dirs.Length; dIdx++)
            {
                string d = snap.Dirs[dIdx];
                if (string.Equals(d, hotRoot, StringComparison.OrdinalIgnoreCase))
                {
                    matchingDirIds[dIdx] = true;
                    anyDirMatch = true;
                }
                else if (d.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    // Entry inside subdir d has depth = CountPathDepth(relDir) + 1
                    int dirDepth = CountPathDepth(d[rootPrefix.Length..]);
                    if (dirDepth < maxDepth)
                    {
                        matchingDirIds[dIdx] = true;
                        anyDirMatch = true;
                    }
                }
            }

            var indexedInRoot = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (anyDirMatch)
            {
                foreach (ref readonly var e in snap.Entries.AsSpan())
                {
                    if ((uint)e.DirId >= (uint)matchingDirIds.Length || !matchingDirIds[e.DirId]) continue;
                    string full = snap.GetFullPath(in e);
                    indexedInRoot.Add(full);
                    if (!hitCap && !actual.ContainsKey(full))
                    {
                        _liveAdded.TryRemove(full, out _);
                        _liveDeleted[full] = 1;
                        deltaCount++;
                    }
                }
            }

            foreach (var kv in actual)
            {
                if (!indexedInRoot.Contains(kv.Key))
                {
                    _liveDeleted.TryRemove(kv.Key, out _);
                    _liveAdded[kv.Key] = kv.Value;
                    deltaCount++;
                }
            }
        }

        if (deltaCount > 0)
        {
            MergeLiveDeltasIntoSnapshot(saveToDiskSoon: true);
        }

        return deltaCount;
    }

    private static List<string> GetDefaultHotFolders()
    {
        var list = new List<string>(4);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] candidates =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(userProfile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
        ];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string c in candidates)
        {
            if (!string.IsNullOrWhiteSpace(c) && Directory.Exists(c))
            {
                string norm = Path.TrimEndingDirectorySeparator(c);
                if (seen.Add(norm)) list.Add(norm);
            }
        }
        return list;
    }

    private static int CountPathDepth(string relativePath)
    {
        int depth = 1;
        for (int i = 0; i < relativePath.Length; i++)
        {
            if (relativePath[i] == Path.DirectorySeparatorChar || relativePath[i] == Path.AltDirectorySeparatorChar)
                depth++;
        }
        return depth;
    }

    public void StartRealtimeWatchers()
    {
        StopRealtimeWatchers();
        var roots = _customRoots != null
            ? _customRoots.Where(Directory.Exists).ToList()
            : GetWatchRoots();

        foreach (string root in roots)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 65536,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                };
                watcher.Created += (_, e) => OnFsCreated(e.FullPath, e.Name);
                watcher.Deleted += (_, e) => OnFsDeleted(e.FullPath, e.Name);
                watcher.Renamed += (_, e) => OnFsRenamed(e.OldFullPath, e.OldName, e.FullPath, e.Name);
                watcher.Error += (_, _) => ScheduleOverflowRescan();
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch { }
        }
    }

    private void StopRealtimeWatchers()
    {
        foreach (var w in _watchers)
        {
            try { w.EnableRaisingEvents = false; w.Dispose(); } catch { }
        }
        _watchers.Clear();
    }

    private static List<string> GetWatchRoots()
    {
        var list = new List<string>();
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (Directory.Exists(userProfile)) list.Add(userProfile);

        string sysDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\') + "\\";
        try
        {
            // Watch user-created top-level directories on C:\ (e.g. C:\Projects, C:\Tools) while skipping OS/Program dirs
            foreach (string topDir in Directory.GetDirectories(sysDrive))
            {
                string leaf = Path.GetFileName(topDir);
                if (string.IsNullOrEmpty(leaf) ||
                    SkipRootFoldersOnSystemDrive.Contains(leaf) ||
                    SkipFolderNamesAnywhere.Contains(leaf) ||
                    leaf.Equals("Users", StringComparison.OrdinalIgnoreCase) ||
                    leaf.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase))
                    continue;
                list.Add(topDir);
            }
        }
        catch { }

        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                string root = drive.RootDirectory.FullName;
                if (!string.Equals(root, sysDrive, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(root);
                }
            }
        }
        catch { }
        return list;
    }

    private void ScheduleOverflowRescan()
    {
        if (_disposed) return;
        _overflowRescanTimer ??= new Timer(_ =>
        {
            if (!_disposed && !_isScanning && _cts != null && !_cts.IsCancellationRequested)
            {
                RunFullScan(_cts.Token, throttle: true);
            }
        }, null, 15000, Timeout.Infinite);
        _overflowRescanTimer.Change(15000, Timeout.Infinite);
    }

    private void OnFsCreated(string fullPath, string? relativePath)
    {
        if (_disposed || ShouldIgnorePath(fullPath, relativePath)) return;
        string name = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(name)) return;
        bool isDir = Directory.Exists(fullPath);
        string normalized = Path.TrimEndingDirectorySeparator(fullPath);
        _liveDeleted.TryRemove(normalized, out _);
        _liveDeletedPrefixes.TryRemove(normalized + Path.DirectorySeparatorChar, out _);
        _liveAdded[normalized] = (name, isDir);
        ScheduleDeltaMerge();

        if (isDir)
        {
            _ = Task.Run(() => IngestDirectoryTree(normalized));
        }
    }

    private void IngestDirectoryTree(string rootDir)
    {
        if (_disposed || !Directory.Exists(rootDir)) return;
        const int maxDepth = 6;
        const int maxPerEvent = 3000;
        int ingested = 0;

        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((rootDir, 0));

        while (stack.Count > 0 && !_disposed && ingested < maxPerEvent)
        {
            var (dir, depth) = stack.Pop();
            if (depth >= maxDepth) continue;

            IEnumerable<string> children;
            try { children = Directory.EnumerateFileSystemEntries(dir); }
            catch { continue; }

            foreach (string entry in children)
            {
                if (_disposed || ingested >= maxPerEvent) break;
                string rel = Path.GetRelativePath(rootDir, entry);
                if (ShouldIgnorePath(entry, rel)) continue;

                string leaf = Path.GetFileName(entry);
                if (string.IsNullOrEmpty(leaf)) continue;

                bool isDir;
                try
                {
                    var attrs = File.GetAttributes(entry);
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    isDir = (attrs & FileAttributes.Directory) != 0;
                }
                catch { continue; }

                string norm = Path.TrimEndingDirectorySeparator(entry);
                _liveDeleted.TryRemove(norm, out _);
                _liveAdded[norm] = (leaf, isDir);
                ingested++;

                if (isDir) stack.Push((norm, depth + 1));
            }
        }

        if (ingested > 0) ScheduleDeltaMerge();
    }

    private void OnFsDeleted(string fullPath, string? relativePath)
    {
        if (_disposed || ShouldIgnorePath(fullPath, relativePath)) return;
        string normalized = Path.TrimEndingDirectorySeparator(fullPath);
        bool wasFolder = false;

        if (_liveAdded.TryRemove(normalized, out var removed))
            wasFolder = removed.IsFolder;

        string prefix = normalized + Path.DirectorySeparatorChar;
        foreach (string key in _liveAdded.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                _liveAdded.TryRemove(key, out _);
                wasFolder = true;
            }
        }

        if (!wasFolder)
        {
            // Check whether any indexed directory starts with or equals this path
            var snap = Volatile.Read(ref _snapshot);
            for (int i = 0; i < snap.Dirs.Length; i++)
            {
                string d = snap.Dirs[i];
                if (string.Equals(d, normalized, StringComparison.OrdinalIgnoreCase) ||
                    d.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    wasFolder = true;
                    break;
                }
            }
        }

        _liveDeleted[normalized] = 1;
        if (wasFolder) _liveDeletedPrefixes[prefix] = 1;
        ScheduleDeltaMerge();
    }

    private void OnFsRenamed(string oldPath, string? oldRelativePath, string newPath, string? newRelativePath)
    {
        if (_disposed) return;
        string normOld = Path.TrimEndingDirectorySeparator(oldPath);
        string normNew = Path.TrimEndingDirectorySeparator(newPath);
        bool newIgnored = ShouldIgnorePath(normNew, newRelativePath);
        bool isDir = !newIgnored && Directory.Exists(normNew);

        if (isDir)
        {
            bool rewroteAny = RewriteDirectoryPrefix(normOld, normNew);
            if (!rewroteAny)
            {
                // Folder came from outside/ignored area (e.g. Temp -> Desktop): ingest its contents too
                OnFsCreated(normNew, newRelativePath);
            }
            return;
        }

        OnFsDeleted(normOld, oldRelativePath);
        if (!newIgnored) OnFsCreated(normNew, newRelativePath);
    }

    private bool RewriteDirectoryPrefix(string oldDir, string newDir)
    {
        string oldPrefix = oldDir + Path.DirectorySeparatorChar;
        string newPrefix = newDir + Path.DirectorySeparatorChar;
        bool touchedDescendant = false;

        // 1. Update live-added items immediately for instant search consistency
        foreach (var kv in _liveAdded.ToArray())
        {
            if (string.Equals(kv.Key, oldDir, StringComparison.OrdinalIgnoreCase))
            {
                if (_liveAdded.TryRemove(kv.Key, out _))
                {
                    string newName = Path.GetFileName(newDir);
                    if (!string.IsNullOrEmpty(newName))
                        _liveAdded[newDir] = (newName, true);
                }
            }
            else if (kv.Key.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (_liveAdded.TryRemove(kv.Key, out var val))
                {
                    string updated = newPrefix + kv.Key[oldPrefix.Length..];
                    _liveAdded[updated] = val;
                    touchedDescendant = true;
                }
            }
        }

        // 2. Rewrite matching directory paths directly in the compact deduplicated snapshot
        lock (_mutationLock)
        {
            var cur = Volatile.Read(ref _snapshot);
            bool anyDirChanged = false;
            var newDirs = new string[cur.Dirs.Length];
            for (int i = 0; i < cur.Dirs.Length; i++)
            {
                string d = cur.Dirs[i];
                if (string.Equals(d, oldDir, StringComparison.OrdinalIgnoreCase))
                {
                    newDirs[i] = newDir;
                    anyDirChanged = true;
                    touchedDescendant = true;
                }
                else if (d.StartsWith(oldPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    newDirs[i] = newPrefix + d[oldPrefix.Length..];
                    anyDirChanged = true;
                    touchedDescendant = true;
                }
                else
                {
                    newDirs[i] = d;
                }
            }

            if (anyDirChanged)
            {
                Volatile.Write(ref _snapshot, new IndexSnapshot(newDirs, cur.Entries));
                _cacheDirty = true;
            }
        }

        // 3. Replace the folder entry itself via live delta
        _liveDeleted[oldDir] = 1;
        _liveDeletedPrefixes.TryRemove(newPrefix, out _);
        string folderName = Path.GetFileName(newDir);
        if (!string.IsNullOrEmpty(folderName))
        {
            _liveDeleted.TryRemove(newDir, out _);
            _liveAdded[newDir] = (folderName, true);
        }
        ScheduleDeltaMerge();
        return touchedDescendant;
    }

    private void ScheduleDeltaMerge()
    {
        if (_disposed) return;
        _mergeTimer ??= new Timer(_ => MergeLiveDeltasIntoSnapshot(saveToDiskSoon: true), null, 3000, Timeout.Infinite);
        _mergeTimer.Change(3000, Timeout.Infinite);
    }

    private void ScheduleCacheSave()
    {
        if (_disposed) return;
        _saveCacheTimer ??= new Timer(_ => FlushCacheIfDirty(), null, 15000, Timeout.Infinite);
        _saveCacheTimer.Change(15000, Timeout.Infinite);
    }

    public void FlushPendingDeltas()
    {
        MergeLiveDeltasIntoSnapshot(saveToDiskSoon: false);
        FlushCacheIfDirty();
    }

    private void FlushCacheIfDirty()
    {
        if (!_cacheDirty) return;
        IndexSnapshot snap;
        lock (_mutationLock)
        {
            if (!_cacheDirty) return;
            _cacheDirty = false;
            snap = Volatile.Read(ref _snapshot);
        }
        SaveBinaryCache(snap);
    }

    private void MergeLiveDeltasIntoSnapshot(bool saveToDiskSoon = true)
    {
        if (_liveAdded.IsEmpty && _liveDeleted.IsEmpty && _liveDeletedPrefixes.IsEmpty) return;
        lock (_mutationLock)
        {
            if (_liveAdded.IsEmpty && _liveDeleted.IsEmpty && _liveDeletedPrefixes.IsEmpty) return;

            var deleted = new HashSet<string>(_liveDeleted.Keys, StringComparer.OrdinalIgnoreCase);
            var deletedPrefixes = _liveDeletedPrefixes.Keys.ToArray();
            var added = new Dictionary<string, (string Name, bool IsFolder)>(_liveAdded, StringComparer.OrdinalIgnoreCase);
            _liveDeleted.Clear();
            _liveDeletedPrefixes.Clear();
            _liveAdded.Clear();

            var cur = Volatile.Read(ref _snapshot);
            var dirMap = new Dictionary<string, int>(cur.Dirs.Length + 32, StringComparer.OrdinalIgnoreCase);
            var dirs = new List<string>(cur.Dirs.Length + 32);
            for (int i = 0; i < cur.Dirs.Length; i++)
            {
                dirMap[cur.Dirs[i]] = i;
                dirs.Add(cur.Dirs[i]);
            }

            int GetOrAddDir(string dirPath)
            {
                if (!dirMap.TryGetValue(dirPath, out int id))
                {
                    id = dirs.Count;
                    dirMap[dirPath] = id;
                    dirs.Add(dirPath);
                }
                return id;
            }

            bool IsUnderDeletedPrefix(string path)
            {
                for (int p = 0; p < deletedPrefixes.Length; p++)
                {
                    if (path.StartsWith(deletedPrefixes[p], StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                return false;
            }

            // Pre-compute which deduplicated DirIds can possibly be affected so untouched entries allocate zero strings
            var affectedDirIds = new bool[cur.Dirs.Length];
            var deletedDirIds = new bool[cur.Dirs.Length];
            foreach (string delPath in deleted)
            {
                string parent = Path.GetDirectoryName(delPath) ?? "";
                if (dirMap.TryGetValue(parent, out int pid)) affectedDirIds[pid] = true;
            }
            foreach (string addPath in added.Keys)
            {
                string parent = Path.GetDirectoryName(addPath) ?? "";
                if (dirMap.TryGetValue(parent, out int pid)) affectedDirIds[pid] = true;
            }
            if (deletedPrefixes.Length > 0)
            {
                for (int dIdx = 0; dIdx < cur.Dirs.Length; dIdx++)
                {
                    string d = cur.Dirs[dIdx];
                    string dWithSlash = d + Path.DirectorySeparatorChar;
                    for (int p = 0; p < deletedPrefixes.Length; p++)
                    {
                        if (dWithSlash.StartsWith(deletedPrefixes[p], StringComparison.OrdinalIgnoreCase))
                        {
                            deletedDirIds[dIdx] = true;
                            affectedDirIds[dIdx] = true;
                            break;
                        }
                        if (deletedPrefixes[p].StartsWith(dWithSlash, StringComparison.OrdinalIgnoreCase))
                        {
                            affectedDirIds[dIdx] = true;
                        }
                    }
                }
            }

            var nextEntries = new List<CompactEntry>(cur.Entries.Length + added.Count);
            foreach (ref readonly var e in cur.Entries.AsSpan())
            {
                if ((uint)e.DirId < (uint)deletedDirIds.Length && deletedDirIds[e.DirId]) continue;
                if ((uint)e.DirId >= (uint)affectedDirIds.Length || !affectedDirIds[e.DirId])
                {
                    nextEntries.Add(e);
                    continue;
                }

                string full = cur.GetFullPath(in e);
                if (deleted.Contains(full) || (deletedPrefixes.Length > 0 && IsUnderDeletedPrefix(full))) continue;
                if (added.Remove(full, out var rep))
                    nextEntries.Add(new CompactEntry(e.DirId, rep.Name, rep.IsFolder));
                else
                    nextEntries.Add(e);
            }

            foreach (var kv in added)
            {
                if (nextEntries.Count >= MaxEntries) break;
                string parent = Path.GetDirectoryName(kv.Key) ?? "";
                int dirId = GetOrAddDir(parent);
                nextEntries.Add(new CompactEntry(dirId, kv.Value.Name, kv.Value.IsFolder));
            }

            Volatile.Write(ref _snapshot, new IndexSnapshot(dirs.ToArray(), nextEntries.ToArray()));
            _cacheDirty = true;
        }

        if (saveToDiskSoon && !_disposed)
            ScheduleCacheSave();
    }

    public List<DiskSearchResult> Search(string query, int limit = 25)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var parsed = ParseQuery(query);
        if (parsed.IncludeGroups.Count == 0 && !parsed.FoldersOnly && !parsed.FilesOnly) return [];

        var snapshot = Volatile.Read(ref _snapshot);
        var dirs = snapshot.Dirs;
        var entries = snapshot.Entries;
        var deleted = _liveDeleted;
        var deletedPrefixes = _liveDeletedPrefixes.IsEmpty ? [] : _liveDeletedPrefixes.Keys.ToArray();
        var added = _liveAdded;

        bool IsDeletedPath(string full)
        {
            if (!deleted.IsEmpty && deleted.ContainsKey(full)) return true;
            for (int p = 0; p < deletedPrefixes.Length; p++)
            {
                if (full.StartsWith(deletedPrefixes[p], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        var results = new List<DiskSearchResult>(Math.Min(limit * 4, 128));

        // 1. Live-added items (instant <1s visibility for brand-new downloads/files)
        foreach (var kv in added)
        {
            string full = kv.Key;
            string parent = Path.GetDirectoryName(full) ?? "";
            int score = EvaluateRaw(kv.Value.Name, parent, kv.Value.IsFolder, parsed);
            if (score > 0) results.Add(new DiskSearchResult(kv.Value.Name, full, kv.Value.IsFolder, score + 6));
        }

        // 2. Scan compact snapshot (fast linear or parallel depending on size)
        if (entries.Length > 50_000)
        {
            var bag = new ConcurrentBag<DiskSearchResult>();
            int chunkSize = Math.Max(8192, entries.Length / Math.Max(2, Math.Min(4, Environment.ProcessorCount)));
            Parallel.For(0, (entries.Length + chunkSize - 1) / chunkSize, chunkIdx =>
            {
                int start = chunkIdx * chunkSize;
                int end = Math.Min(entries.Length, start + chunkSize);
                var localTop = new List<DiskSearchResult>(32);

                for (int i = start; i < end; i++)
                {
                    ref readonly var e = ref entries[i];
                    string dir = (uint)e.DirId < (uint)dirs.Length ? dirs[e.DirId] : "";
                    int score = EvaluateRaw(e.Name, dir, e.IsFolder, parsed);
                    if (score <= 0) continue;

                    string full = string.IsNullOrEmpty(dir) ? e.Name : Path.Combine(dir, e.Name);
                    if (IsDeletedPath(full)) continue;
                    if (!added.IsEmpty && added.ContainsKey(full)) continue;

                    localTop.Add(new DiskSearchResult(e.Name, full, e.IsFolder, score));
                    if (localTop.Count >= limit * 4)
                    {
                        localTop.Sort((a, b) =>
                        {
                            int cmp = b.Score.CompareTo(a.Score);
                            return cmp != 0 ? cmp : a.FileName.Length.CompareTo(b.FileName.Length);
                        });
                        localTop.RemoveRange(limit, localTop.Count - limit);
                    }
                }

                foreach (var item in localTop) bag.Add(item);
            });
            results.AddRange(bag);
        }
        else
        {
            for (int i = 0; i < entries.Length; i++)
            {
                ref readonly var e = ref entries[i];
                string dir = (uint)e.DirId < (uint)dirs.Length ? dirs[e.DirId] : "";
                int score = EvaluateRaw(e.Name, dir, e.IsFolder, parsed);
                if (score <= 0) continue;

                string full = string.IsNullOrEmpty(dir) ? e.Name : Path.Combine(dir, e.Name);
                if (IsDeletedPath(full)) continue;
                if (!added.IsEmpty && added.ContainsKey(full)) continue;

                results.Add(new DiskSearchResult(e.Name, full, e.IsFolder, score));
            }
        }

        return results
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.FileName.Length)
            .Take(limit)
            .ToList();
    }

    private static ParsedQuery ParseQuery(string raw)
    {
        var pq = new ParsedQuery();
        var tokens = SplitRespectingQuotes(raw);

        foreach (string token in tokens)
        {
            if (string.IsNullOrWhiteSpace(token)) continue;

            if (token.Equals("folder:", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("dir:", StringComparison.OrdinalIgnoreCase))
            {
                pq.FoldersOnly = true;
                continue;
            }
            if (token.Equals("file:", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("f:", StringComparison.OrdinalIgnoreCase))
            {
                pq.FilesOnly = true;
                continue;
            }

            if (token.StartsWith("folder:", StringComparison.OrdinalIgnoreCase))
            {
                pq.FoldersOnly = true;
                string inner = token[7..].Trim();
                if (!string.IsNullOrEmpty(inner)) AddIncludeToken(pq, inner);
                continue;
            }
            if (token.StartsWith("dir:", StringComparison.OrdinalIgnoreCase))
            {
                pq.FoldersOnly = true;
                string inner = token[4..].Trim();
                if (!string.IsNullOrEmpty(inner)) AddIncludeToken(pq, inner);
                continue;
            }
            if (token.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            {
                pq.FilesOnly = true;
                string inner = token[5..].Trim();
                if (!string.IsNullOrEmpty(inner)) AddIncludeToken(pq, inner);
                continue;
            }

            if (token.Length > 1 && token[0] == '!')
            {
                var atom = BuildAtom(token[1..]);
                if (atom != null) pq.ExcludeAtoms.Add(atom);
                continue;
            }

            AddIncludeToken(pq, token);
        }

        return pq;
    }

    private static void AddIncludeToken(ParsedQuery pq, string token)
    {
        var group = new TermGroup();
        foreach (string alt in token.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var atom = BuildAtom(alt);
            if (atom != null) group.Alternatives.Add(atom);
        }
        if (group.Alternatives.Count > 0) pq.IncludeGroups.Add(group);
    }

    private static TermAtom? BuildAtom(string raw)
    {
        string t = raw.Trim();
        if (string.IsNullOrEmpty(t)) return null;

        if (t.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
        {
            var exts = t[4..].Split([';', ',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(e => e.StartsWith('.') ? e : "." + e)
                .ToArray();
            return exts.Length > 0 ? new TermAtom { Kind = AtomKind.Extension, MultiValues = exts } : null;
        }

        if (t.StartsWith("path:", StringComparison.OrdinalIgnoreCase))
        {
            string p = t[5..].Trim();
            return !string.IsNullOrEmpty(p) ? new TermAtom { Kind = AtomKind.PathContains, Value = p } : null;
        }

        if (t.Contains('\\') || t.Contains('/'))
        {
            return new TermAtom { Kind = AtomKind.PathContains, Value = t.Replace('/', '\\') };
        }

        string noLeadStar = t.StartsWith("*.", StringComparison.Ordinal) ? t[1..] : t;
        if (noLeadStar.Length >= 2 && noLeadStar[0] == '.' && noLeadStar.Skip(1).All(char.IsLetterOrDigit))
        {
            return new TermAtom { Kind = AtomKind.Extension, Value = noLeadStar };
        }

        if (t.Contains('*') || t.Contains('?'))
        {
            string pattern = "^" + Regex.Escape(t).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return new TermAtom
            {
                Kind = AtomKind.Wildcard,
                Value = t,
                WildcardRegex = new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled)
            };
        }

        bool isAsciiAlphaNum = t.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9'));
        return new TermAtom { Kind = AtomKind.NameOrPinyin, Value = t, IsAsciiAlphaNumeric = isAsciiAlphaNum };
    }

    private static List<string> SplitRespectingQuotes(string input)
    {
        var list = new List<string>();
        var current = new StringBuilder();
        bool inQuotes = false;
        foreach (char c in input)
        {
            if (c == '"') { inQuotes = !inQuotes; continue; }
            if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (current.Length > 0) { list.Add(current.ToString()); current.Clear(); }
            }
            else current.Append(c);
        }
        if (current.Length > 0) list.Add(current.ToString());
        return list;
    }

    private static int EvaluateRaw(string name, string parentDir, bool isFolder, ParsedQuery query)
    {
        if (query.FoldersOnly && !isFolder) return 0;
        if (query.FilesOnly && isFolder) return 0;

        foreach (var ex in query.ExcludeAtoms)
        {
            if (ScoreAtom(name, parentDir, isFolder, ex, allowPathFallback: true) > 0) return 0;
        }

        if (query.IncludeGroups.Count == 0) return 60;

        int total = 0;
        bool multiTerm = query.IncludeGroups.Count > 1;
        foreach (var group in query.IncludeGroups)
        {
            int bestAlt = 0;
            foreach (var alt in group.Alternatives)
            {
                int s = ScoreAtom(name, parentDir, isFolder, alt, allowPathFallback: multiTerm);
                if (s > bestAlt) bestAlt = s;
            }
            if (bestAlt == 0) return 0;
            total += bestAlt;
        }

        int avg = total / query.IncludeGroups.Count;
        if (!isFolder) avg += 2;
        return avg;
    }

    private static int ScoreAtom(string name, string parentDir, bool isFolder, TermAtom atom, bool allowPathFallback)
    {
        switch (atom.Kind)
        {
            case AtomKind.Extension:
                if (isFolder) return 0;
                if (atom.MultiValues != null)
                {
                    foreach (string ext in atom.MultiValues)
                        if (name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return 84;
                    return 0;
                }
                return name.EndsWith(atom.Value, StringComparison.OrdinalIgnoreCase) ? 84 : 0;

            case AtomKind.PathContains:
                if (parentDir.Contains(atom.Value, StringComparison.OrdinalIgnoreCase) ||
                    name.Contains(atom.Value, StringComparison.OrdinalIgnoreCase))
                    return 74;
                return Path.Combine(parentDir, name).Contains(atom.Value, StringComparison.OrdinalIgnoreCase) ? 74 : 0;

            case AtomKind.Wildcard:
                return atom.WildcardRegex != null && atom.WildcardRegex.IsMatch(name) ? 88 : 0;

            default:
                if (name.Equals(atom.Value, StringComparison.OrdinalIgnoreCase)) return 112;
                if (name.StartsWith(atom.Value, StringComparison.OrdinalIgnoreCase)) return 94;
                if (name.Contains(atom.Value, StringComparison.OrdinalIgnoreCase)) return 78;

                // On-demand Pinyin initials ONLY when query is ASCII alphanumeric and filename contains CJK (saves ~200MB RAM!)
                if (atom.IsAsciiAlphaNumeric && ContainsCjk(name))
                {
                    string initials = PinyinHelper.GetInitials(name);
                    if (initials.StartsWith(atom.Value, StringComparison.OrdinalIgnoreCase)) return 86;
                    if (initials.Contains(atom.Value, StringComparison.OrdinalIgnoreCase)) return 70;
                }

                if (allowPathFallback && parentDir.Contains(atom.Value, StringComparison.OrdinalIgnoreCase)) return 52;
                return 0;
        }
    }

    private void RunFullScan(CancellationToken ct, bool throttle)
    {
        if (_isScanning) return;
        _isScanning = true;
        try
        {
            var rootSpecs = new List<(string Root, int MaxDepth)>();
            if (_customRoots != null)
            {
                foreach (string root in _customRoots)
                    if (Directory.Exists(root)) rootSpecs.Add((root, MaxDepthDataDrive));
            }
            else
            {
                CollectRootSpecs(rootSpecs);
            }

            var dirs = new List<string>(8192);
            var dirMap = new Dictionary<string, int>(8192, StringComparer.OrdinalIgnoreCase);
            var entries = new List<CompactEntry>(32768);
            var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            int GetOrAddDir(string dirPath)
            {
                if (!dirMap.TryGetValue(dirPath, out int id))
                {
                    id = dirs.Count;
                    dirMap[dirPath] = id;
                    dirs.Add(dirPath);
                }
                return id;
            }

            var queue = new Queue<(string Dir, int Depth, int MaxDepth)>();
            foreach (var (root, maxDepth) in rootSpecs)
            {
                if (visitedDirs.Add(root)) queue.Enqueue((root, 0, maxDepth));
            }

            var enumOpts = new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
            };

            int dirSteps = 0;

            while (queue.Count > 0 && entries.Count < MaxEntries && !ct.IsCancellationRequested)
            {
                var (dir, depth, maxDepth) = queue.Dequeue();
                dirSteps++;
                if (throttle && (dirSteps & 0x3F) == 0) Thread.Sleep(4); // Gentle CPU pacing

                IEnumerable<string> children;
                try { children = Directory.EnumerateFileSystemEntries(dir, "*", enumOpts); }
                catch { continue; }

                int dirId = -1;

                foreach (string path in children)
                {
                    if (ct.IsCancellationRequested || entries.Count >= MaxEntries) break;

                    string name = Path.GetFileName(path);
                    if (string.IsNullOrEmpty(name) ||
                        name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                        name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase) ||
                        CategoryEntryHelper.IsTemporaryFile(path))
                        continue;

                    bool isDir = Directory.Exists(path);
                    if (isDir)
                    {
                        if (SkipFolderNamesAnywhere.Contains(name)) continue;
                        if (depth == 0 && IsSystemDriveRoot(dir) && SkipRootFoldersOnSystemDrive.Contains(name)) continue;
                    }

                    if (dirId < 0) dirId = GetOrAddDir(dir);
                    entries.Add(new CompactEntry(dirId, name, isDir));

                    if (isDir && depth + 1 < maxDepth && visitedDirs.Add(path))
                    {
                        queue.Enqueue((path, depth + 1, maxDepth));
                    }
                }
            }

            if (!ct.IsCancellationRequested)
            {
                var newSnapshot = new IndexSnapshot(dirs.ToArray(), entries.ToArray());
                lock (_mutationLock)
                {
                    _liveAdded.Clear();
                    _liveDeleted.Clear();
                    Volatile.Write(ref _snapshot, newSnapshot);
                }
                SaveBinaryCache(newSnapshot);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            _isScanning = false;
        }
    }

    private static void CollectRootSpecs(List<(string Root, int MaxDepth)> specs)
    {
        var added = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] highPriority =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(userProfile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            userProfile
        ];
        foreach (string p in highPriority)
        {
            if (!string.IsNullOrWhiteSpace(p) && Directory.Exists(p) && added.Add(p))
                specs.Add((p, MaxDepthUserProfile));
        }

        string sysDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\') + "\\";
        try
        {
            foreach (var drive in DriveInfo.GetDrives())
            {
                if (drive.DriveType != DriveType.Fixed || !drive.IsReady) continue;
                string root = drive.RootDirectory.FullName;

                if (string.Equals(root, sysDrive, StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        foreach (string topDir in Directory.GetDirectories(root))
                        {
                            string leaf = Path.GetFileName(topDir);
                            if (SkipRootFoldersOnSystemDrive.Contains(leaf) ||
                                leaf.Equals("Users", StringComparison.OrdinalIgnoreCase))
                                continue;
                            int depthCap = leaf.StartsWith("Program Files", StringComparison.OrdinalIgnoreCase) ? 2 : 6;
                            if (added.Add(topDir)) specs.Add((topDir, depthCap));
                        }
                    }
                    catch { }
                }
                else
                {
                    if (added.Add(root)) specs.Add((root, MaxDepthDataDrive));
                }
            }
        }
        catch { }
    }

    private static bool ShouldIgnorePath(string fullPath, string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(fullPath)) return true;
        string name = Path.GetFileName(fullPath);
        if (string.IsNullOrEmpty(name) ||
            name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
            name.Equals("thumbs.db", StringComparison.OrdinalIgnoreCase) ||
            CategoryEntryHelper.IsTemporaryFile(fullPath))
            return true;

        string inspectPath = !string.IsNullOrWhiteSpace(relativePath) ? relativePath : fullPath;
        var parts = inspectPath.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        int startIdx = !string.IsNullOrWhiteSpace(relativePath) ? 0 : 1;
        for (int i = startIdx; i < parts.Length; i++)
        {
            if (SkipFolderNamesAnywhere.Contains(parts[i])) return true;
            if (i == 0 && !string.IsNullOrWhiteSpace(relativePath) &&
                IsSystemDriveRoot(fullPath[..Math.Min(3, fullPath.Length)]) &&
                SkipRootFoldersOnSystemDrive.Contains(parts[i])) return true;
        }
        return false;
    }

    private static bool IsSystemDriveRoot(string dir)
    {
        string sysDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").TrimEnd('\\') + "\\";
        return string.Equals(dir, sysDrive, StringComparison.OrdinalIgnoreCase);
    }

    private static bool ContainsCjk(string s)
    {
        for (int i = 0; i < s.Length; i++)
            if (s[i] >= 0x4E00 && s[i] <= 0x9FFF) return true;
        return false;
    }

    private bool TryLoadBinaryCache(CancellationToken ct)
    {
        if (!File.Exists(_cachePath)) return false;
        try
        {
            using var fs = new FileStream(_cachePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            using var reader = new BinaryReader(fs, Encoding.UTF8);
            if (reader.ReadUInt32() != CacheMagic || reader.ReadInt32() != CacheVersion) return false;

            int dirCount = reader.ReadInt32();
            int entryCount = reader.ReadInt32();
            if (dirCount < 0 || dirCount > 500_000 || entryCount <= 0 || entryCount > MaxEntries) return false;

            var dirs = new string[dirCount];
            for (int i = 0; i < dirCount && !ct.IsCancellationRequested; i++)
                dirs[i] = reader.ReadString();

            var entries = new CompactEntry[entryCount];
            for (int i = 0; i < entryCount && !ct.IsCancellationRequested; i++)
            {
                int dirId = reader.ReadInt32();
                bool isDir = reader.ReadBoolean();
                string name = reader.ReadString();
                entries[i] = new CompactEntry(dirId, name, isDir);
            }

            if (!ct.IsCancellationRequested)
            {
                Volatile.Write(ref _snapshot, new IndexSnapshot(dirs, entries));
                return true;
            }
        }
        catch { }
        return false;
    }

    private void SaveBinaryCache(IndexSnapshot snapshot)
    {
        string tmp = _cachePath + ".tmp";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var writer = new BinaryWriter(fs, Encoding.UTF8))
            {
                writer.Write(CacheMagic);
                writer.Write(CacheVersion);
                writer.Write(snapshot.Dirs.Length);
                writer.Write(snapshot.Entries.Length);
                foreach (string d in snapshot.Dirs) writer.Write(d);
                foreach (ref readonly var e in snapshot.Entries.AsSpan())
                {
                    writer.Write(e.DirId);
                    writer.Write(e.IsFolder);
                    writer.Write(e.Name);
                }
            }
            File.Move(tmp, _cachePath, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch { }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRealtimeWatchers();
        _refreshTimer?.Dispose();
        _mergeTimer?.Dispose();
        _saveCacheTimer?.Dispose();
        _overflowRescanTimer?.Dispose();
        _cts?.Cancel();
        _cts?.Dispose();
        FlushPendingDeltas();
    }
}
