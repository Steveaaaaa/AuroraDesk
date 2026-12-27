using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace AuroraDesk.Native;

/// <summary>
/// Lightweight Win32 query to detect true full-screen third-party games/videos
/// or locked workstation so background widgets can pause sampling &amp; save CPU/battery.
/// Never treats the desktop shell (Progman / WorkerW / Wallpaper Engine / Taskbar) or
/// AuroraDesk itself as a fullscreen app.
/// </summary>
public static class FullscreenDetector
{
    private const int QunsNotPresent = 1;
    private const int QunsBusy = 2;
    private const int QunsRunningD3dFullScreen = 3;
    private const int QunsPresentationMode = 4;

    private const uint MonitorDefaultToNearest = 2;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    public static bool IsFullscreenOrAway()
    {
        try
        {
            if (SHQueryUserNotificationState(out int state) != 0)
                return false;

            // Screensaver or locked workstation
            if (state == QunsNotPresent)
                return true;

            if (state is not (QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode))
                return false;

            // Verify the foreground window is actually a third-party app (not desktop/Progman/WorkerW/Wallpaper Engine)
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;

            GetWindowThreadProcessId(fg, out uint fgPid);
            if (fgPid == (uint)Environment.ProcessId) return false;

            var sb = new StringBuilder(64);
            GetClassNameW(fg, sb, sb.Capacity);
            string cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow"
                or "TopLevelWindowForOverflowXamlIsland" or "WPEVideoWallpaper")
            {
                return false;
            }

            try
            {
                string procName = Process.GetProcessById((int)fgPid).ProcessName;
                if (procName.Equals("explorer", StringComparison.OrdinalIgnoreCase) ||
                    procName.StartsWith("wallpaper", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
            catch { }

            if (IsIconic(fg)) return false;

            if (state == QunsRunningD3dFullScreen)
                return true;

            return IsWindowCoveringMonitor(fg);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsWindowCoveringMonitor(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out RECT wr)) return false;
        IntPtr mon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        if (mon == IntPtr.Zero) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(mon, ref mi)) return false;
        return wr.Left <= mi.rcMonitor.Left &&
               wr.Top <= mi.rcMonitor.Top &&
               wr.Right >= mi.rcMonitor.Right &&
               wr.Bottom >= mi.rcMonitor.Bottom;
    }
}