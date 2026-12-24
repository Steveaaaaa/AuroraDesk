using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AuroraDesk.Native;

public static class ShortcutResolver
{
    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, int fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    public sealed record ShortcutInfo(
        string TargetPath,
        string Description,
        string Arguments,
        string WorkingDirectory,
        string IconLocation);

    public static (string TargetPath, string Description) ResolveLnk(string lnkPath)
    {
        var info = ResolveLnkDetailed(lnkPath);
        return (info.TargetPath, info.Description);
    }

    public static ShortcutInfo ResolveLnkDetailed(string lnkPath)
    {
        object? comLink = null;
        try
        {
            comLink = new ShellLink();
            var link = (IShellLinkW)comLink;
            ((IPersistFile)link).Load(lnkPath, 0);
            var sbPath = new StringBuilder(520);
            var sbDesc = new StringBuilder(520);
            var sbArgs = new StringBuilder(520);
            var sbWorkDir = new StringBuilder(520);
            var sbIcon = new StringBuilder(520);
            link.GetPath(sbPath, sbPath.Capacity, IntPtr.Zero, 0);
            link.GetDescription(sbDesc, sbDesc.Capacity);
            link.GetArguments(sbArgs, sbArgs.Capacity);
            link.GetWorkingDirectory(sbWorkDir, sbWorkDir.Capacity);
            link.GetIconLocation(sbIcon, sbIcon.Capacity, out _);
            return new ShortcutInfo(
                sbPath.ToString(),
                sbDesc.ToString(),
                sbArgs.ToString(),
                sbWorkDir.ToString(),
                sbIcon.ToString());
        }
        catch
        {
            return new ShortcutInfo("", "", "", "", "");
        }
        finally
        {
            if (comLink != null && Marshal.IsComObject(comLink))
            {
                try { Marshal.ReleaseComObject(comLink); } catch { }
            }
        }
    }

    public sealed record PeMetadata(string CompanyName, string ProductName, string FileDescription);

    public static PeMetadata ReadPeMetadata(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new PeMetadata("", "", "");
        try
        {
            string trimmed = path.Trim().Trim('"');
            if (!System.IO.File.Exists(trimmed)) return new PeMetadata("", "", "");
            string ext = System.IO.Path.GetExtension(trimmed);
            if (!string.Equals(ext, ".exe", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".dll", StringComparison.OrdinalIgnoreCase))
                return new PeMetadata("", "", "");

            var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(trimmed);
            return new PeMetadata(
                info.CompanyName?.Trim() ?? "",
                info.ProductName?.Trim() ?? "",
                info.FileDescription?.Trim() ?? "");
        }
        catch
        {
            return new PeMetadata("", "", "");
        }
    }

    public static (string Url, string IconFile) ResolveUrlShortcut(string urlPath)
    {
        string url = "";
        string icon = "";
        try
        {
            foreach (string rawLine in System.IO.File.ReadLines(urlPath))
            {
                string line = rawLine.Trim();
                if (line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    url = line[4..].Trim();
                else if (line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                    icon = line[9..].Trim();
            }
        }
        catch { }
        return (url, icon);
    }
}
