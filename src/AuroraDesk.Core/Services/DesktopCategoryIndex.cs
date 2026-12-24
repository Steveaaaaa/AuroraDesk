using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Models;

namespace AuroraDesk.Core.Services;

public sealed class DesktopCategoryIndex
{
    private readonly string _desktopPath;
    private readonly string? _publicDesktopPath;
    private readonly ClassifierService _classifier;
    private Dictionary<string, List<string>> _entries = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _virtualEntries = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _publicDesktopEntries = new(StringComparer.OrdinalIgnoreCase);

    public DesktopCategoryIndex(string desktopPath, ClassifierService classifier, string? publicDesktopPath = null)
    {
        _desktopPath = desktopPath;
        _publicDesktopPath = string.IsNullOrWhiteSpace(publicDesktopPath) ||
                             string.Equals(desktopPath, publicDesktopPath, StringComparison.OrdinalIgnoreCase)
            ? null
            : publicDesktopPath;
        _classifier = classifier;
    }

    public int Count { get; private set; }

    public IReadOnlyList<string> GetEntries(string categoryPath) =>
        _entries.TryGetValue(Path.TrimEndingDirectorySeparator(Path.GetFullPath(categoryPath)), out var entries) ? entries : [];

    public bool IsVirtualEntry(string path) =>
        !string.IsNullOrWhiteSpace(path) && _virtualEntries.Contains(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));

    public bool IsPublicDesktopEntry(string path) =>
        !string.IsNullOrWhiteSpace(path) && _publicDesktopEntries.Contains(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));

    public static void SetCategoryOverride(AppConfig config, string itemPath, string targetFolderName)
    {
        if (string.IsNullOrWhiteSpace(itemPath) || string.IsNullOrWhiteSpace(targetFolderName)) return;
        config.CategoryOverrides ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(itemPath));
        config.CategoryOverrides[normalized] = targetFolderName;
    }

    public static void HideItem(AppConfig config, string itemPath)
    {
        if (string.IsNullOrWhiteSpace(itemPath)) return;
        config.HiddenDesktopItems ??= [];
        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(itemPath));
        if (!config.HiddenDesktopItems.Any(x => string.Equals(x, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            config.HiddenDesktopItems.Add(normalized);
        }
    }

    public void Refresh(AppConfig config)
    {
        _entries = new(StringComparer.OrdinalIgnoreCase);
        _virtualEntries = new(StringComparer.OrdinalIgnoreCase);
        _publicDesktopEntries = new(StringComparer.OrdinalIgnoreCase);
        Count = 0;

        var roots = new List<(string Path, bool IsPublic)>();
        if (config.KeepDesktopFilesInPlace && Directory.Exists(_desktopPath))
            roots.Add((_desktopPath, false));
        if (config.IncludePublicDesktop && !string.IsNullOrWhiteSpace(_publicDesktopPath) && Directory.Exists(_publicDesktopPath))
            roots.Add((_publicDesktopPath, true));

        if (roots.Count == 0) return;

        var hidden = new HashSet<string>(config.HiddenDesktopItems ?? [], StringComparer.OrdinalIgnoreCase);

        try
        {
            string hubPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(config.DesktopHubPath));
            var categoryPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var category in config.Categories)
                categoryPaths[category.FolderName] = Path.TrimEndingDirectorySeparator(Path.Combine(hubPath, category.FolderName));

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (root, isPublic) in roots)
            {
                IEnumerable<string> items;
                try
                {
                    items = Directory.EnumerateFileSystemEntries(root, "*", new EnumerationOptions
                    {
                        IgnoreInaccessible = true,
                        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
                    });
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                foreach (string entry in items)
                {
                    string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(entry));
                    if (!seen.Add(normalized) ||
                        hidden.Contains(normalized) ||
                        !CategoryEntryHelper.IsVisibleEntry(normalized) ||
                        normalized.Equals(hubPath, StringComparison.OrdinalIgnoreCase) ||
                        hubPath.StartsWith(normalized + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                        !categoryPaths.TryGetValue(_classifier.ClassifyItem(normalized, config), out var categoryPath))
                    {
                        continue;
                    }

                    if (!_entries.TryGetValue(categoryPath, out var list)) _entries[categoryPath] = list = [];
                    list.Add(normalized);
                    _virtualEntries.Add(normalized);
                    if (isPublic) _publicDesktopEntries.Add(normalized);
                    Count++;
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
