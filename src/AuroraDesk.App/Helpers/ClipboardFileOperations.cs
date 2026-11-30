using System.IO;
using System.Runtime.InteropServices;
using Microsoft.VisualBasic.FileIO;
using Clipboard = System.Windows.Clipboard;
using DataFormats = System.Windows.DataFormats;
using DataObject = System.Windows.DataObject;

namespace AuroraDesk.App.Helpers;

internal static class ClipboardFileOperations
{
    private const string DropEffectFormat = "Preferred DropEffect";
    private const int CopyEffect = 1;
    private const int MoveEffect = 2;

    public static (string[] Files, bool IsCut) Read()
    {
        var data = Clipboard.GetDataObject();
        if (data?.GetData(DataFormats.FileDrop) is not string[] files) return ([], false);

        bool isCut = data.GetData(DropEffectFormat) is MemoryStream effect && effect.Length >= sizeof(int)
            && (BitConverter.ToInt32(effect.ToArray(), 0) & (CopyEffect | MoveEffect)) == MoveEffect;
        return (files, isCut);
    }

    public static bool TryWrite(string[] files, bool isCut)
    {
        try
        {
            var data = new DataObject(DataFormats.FileDrop, files);
            using var effect = new MemoryStream(BitConverter.GetBytes(isCut ? MoveEffect : CopyEffect));
            data.SetData(DropEffectFormat, effect);
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    public static string PasteInto(string destination, AppController controller)
    {
        if (controller.Config.KeepDesktopFilesInPlace) return "当前模式不允许粘贴文件。";

        string[] files;
        bool isCut;
        try { (files, isCut) = Read(); }
        catch (ExternalException) { return "无法读取剪贴板，请重试。"; }
        if (files.Length == 0) return "剪贴板里没有文件。";
        if (!Directory.Exists(destination)) return "目标文件夹不存在。";

        string folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        var failed = new List<string>();
        int changed = 0;
        foreach (string path in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                string source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                bool isDirectory = Directory.Exists(source);
                string name = Path.GetFileName(source);
                if (string.IsNullOrEmpty(name) || (!isDirectory && !File.Exists(source)))
                {
                    failed.Add(path);
                    continue;
                }

                if (isDirectory && IsSameFolderOrChild(folder, source))
                {
                    failed.Add(path);
                    continue;
                }

                if (isCut && string.Equals(Path.GetDirectoryName(source), folder, StringComparison.OrdinalIgnoreCase))
                    continue;

                string target = GetUniquePath(folder, name, isDirectory);
                if (isDirectory && isCut) FileSystem.MoveDirectory(source, target, UIOption.AllDialogs);
                else if (isDirectory) FileSystem.CopyDirectory(source, target, UIOption.AllDialogs);
                else if (isCut) File.Move(source, target);
                else File.Copy(source, target);

                if (isCut)
                {
                    controller.UsageStats.UpdateItemPath(source, target);
                    if (isDirectory) controller.UsageStats.UpdateFolderPrefix(source, target);
                }
                changed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OperationCanceledException or NotSupportedException)
            {
                failed.Add(path);
            }
        }

        if (isCut && failed.Count < files.Length)
        {
            try
            {
                var current = Read();
                if (current.IsCut && current.Files.SequenceEqual(files, StringComparer.OrdinalIgnoreCase))
                {
                    if (failed.Count == 0) Clipboard.Clear();
                    else TryWrite([.. failed], isCut: true);
                }
            }
            catch (ExternalException) { }
        }

        if (changed > 0) controller.NotifyFilesChanged();
        if (failed.Count > 0) return $"已处理 {changed} 项，{failed.Count} 项未能粘贴。";
        return changed == 0 ? "文件已在当前文件夹。" : isCut ? $"已移动 {changed} 项。" : $"已粘贴 {changed} 项。";
    }

    private static bool IsSameFolderOrChild(string folder, string parent)
    {
        string relative = Path.GetRelativePath(parent, folder);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static string GetUniquePath(string folder, string name, bool isDirectory)
    {
        string path = Path.Combine(folder, name);
        string stem = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
        string extension = isDirectory ? "" : Path.GetExtension(name);
        for (int suffix = 2; File.Exists(path) || Directory.Exists(path); suffix++)
            path = Path.Combine(folder, $"{stem} ({suffix}){extension}");
        return path;
    }
}
