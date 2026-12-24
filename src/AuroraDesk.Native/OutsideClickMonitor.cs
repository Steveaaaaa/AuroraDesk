using System;
using System.Runtime.InteropServices;

namespace AuroraDesk.Native;

/// <summary>
/// Safe foreground-window query helper used to determine whether focus moved outside this process
/// without installing a global WH_MOUSE_LL hook (which frequently triggers antivirus heuristics).
/// </summary>
public static class ForegroundProcessHelper
{
    public static bool IsForegroundExternalProcess()
    {
        IntPtr hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return true;
        GetWindowThreadProcessId(hwnd, out uint processId);
        return processId != (uint)Environment.ProcessId;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
