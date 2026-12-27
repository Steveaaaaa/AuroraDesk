using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace AuroraDesk.Native;

/// <summary>
/// Pins desktop widgets to the desktop host (Progman / WorkerW hosting SHELLDLL_DefView) as owned tool windows.
/// Because Windows automatically raises owned windows alongside Progman during Win+D and Win11 bottom-right
/// "Show Desktop", we NEVER force HWND_BOTTOM inside WM_WINDOWPOSCHANGING (which previously pushed widgets
/// behind the raised desktop layer and caused UI-thread EnumWindows stutter on startup).
/// Instead, when a normal third-party app takes foreground, we gently tuck widgets behind that app window.
/// </summary>
public static class DesktopWindowPin
{
    private const int GWL_EXSTYLE = -20;
    private const int GWLP_HWNDPARENT = -8;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int WM_SYSCOMMAND = 0x0112;
    private const int SC_MINIMIZE = 0xF020;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;
    private const uint SWP_NOOWNERZORDER = 0x0200;
    private const uint EventSystemForeground = 0x0003;
    private const uint WinEventOutOfContext = 0x0000;
    private const int SwShowNoActivate = 4;

    private static readonly IntPtr HWND_TOP = IntPtr.Zero;
    private static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    private static readonly int WmTaskbarCreated = (int)RegisterWindowMessageW("TaskbarCreated");

    public static event Action? ExplorerRestarted;

    private static readonly object Sync = new();
    private static readonly List<IntPtr> PinnedHwnds = [];
    private static IntPtr _cachedDesktopHost;
    private static IntPtr _foregroundHook;
    private static WinEventDelegate? _foregroundDelegate;
    private static long _lastExplorerRecoveryMs;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    private delegate void WinEventDelegate(
        IntPtr hWinEventHook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowExW(IntPtr hWndParent, IntPtr hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessageW(string lpString);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(
        uint eventMin, uint eventMax, IntPtr hmodWinEventProc, WinEventDelegate lpfnWinEventProc,
        uint idProcess, uint idThread, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    private static IntPtr GetOrFindDesktopHostWindow()
    {
        if (_cachedDesktopHost != IntPtr.Zero && IsWindow(_cachedDesktopHost))
            return _cachedDesktopHost;

        IntPtr progman = FindWindowW("Progman", null);
        if (progman != IntPtr.Zero &&
            FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
        {
            _cachedDesktopHost = progman;
            return progman;
        }

        IntPtr found = IntPtr.Zero;
        EnumWindows((hwnd, _) =>
        {
            if (FindWindowExW(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            {
                found = hwnd;
                return false;
            }
            return true;
        }, IntPtr.Zero);

        _cachedDesktopHost = found != IntPtr.Zero ? found : progman;
        return _cachedDesktopHost;
    }

    public static void PinToDesktopLayer(Window window, bool noActivate = false)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;

        long exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW;
        if (noActivate) exStyle |= WS_EX_NOACTIVATE;
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));

        IntPtr desktopHost = GetOrFindDesktopHostWindow();
        if (desktopHost != IntPtr.Zero)
        {
            SetWindowLongPtr64(hwnd, GWLP_HWNDPARENT, desktopHost);
        }

        // Initial placement: sit just above desktopHost (never pushed below it on later Show Desktop raises)
        SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);

        lock (Sync)
        {
            if (!PinnedHwnds.Contains(hwnd)) PinnedHwnds.Add(hwnd);
            EnsureWinEventHookLocked();
        }

        window.Closed += (_, _) =>
        {
            lock (Sync) PinnedHwnds.Remove(hwnd);
        };

        var source = HwndSource.FromHwnd(hwnd);
        source?.AddHook(DesktopPinWndProc);
    }

    private static void EnsureWinEventHookLocked()
    {
        if (_foregroundHook != IntPtr.Zero) return;
        _foregroundDelegate = OnForegroundChanged;
        _foregroundHook = SetWinEventHook(
            EventSystemForeground,
            EventSystemForeground,
            IntPtr.Zero,
            _foregroundDelegate,
            0,
            0,
            WinEventOutOfContext);
    }

    private static void OnForegroundChanged(
        IntPtr hWinEventHook, uint eventType, IntPtr fgHwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime)
    {
        if (fgHwnd == IntPtr.Zero || !IsWindow(fgHwnd)) return;

        // If the newly active window is one of our pinned desktop widgets itself, leave Z-order alone
        lock (Sync)
        {
            if (PinnedHwnds.Contains(fgHwnd)) return;
        }

        var sb = new StringBuilder(64);
        GetClassNameW(fgHwnd, sb, sb.Capacity);
        string cls = sb.ToString();

        // Ignore taskbar / Start / Show Desktop / Progman / WorkerW transitions so widgets stay raised with Progman!
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
            or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow"
            or "TopLevelWindowForOverflowXamlIsland")
        {
            // Ensure none of our desktop widgets got minimized during Show Desktop
            List<IntPtr> restoreList;
            lock (Sync)
            {
                PinnedHwnds.RemoveAll(h => !IsWindow(h));
                restoreList = [.. PinnedHwnds];
            }
            foreach (IntPtr h in restoreList)
            {
                if (IsIconic(h)) ShowWindow(h, SwShowNoActivate);
            }
            return;
        }

        // Any normal window (third-party apps OR our own Settings / Wizard / Update / MessageBox dialogs)
        // took foreground: send all desktop widgets to the bottom of normal windows (still above Progman
        // because they are owned by Progman) so widgets never pop up over background app windows.
        SendAllWidgetsToBottom();
    }

    public static void BringAboveWidgets(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;

        SetWindowPos(hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW);
        SetForegroundWindow(hwnd);
        SendAllWidgetsToBottom();
    }

    public static void TuckWidgetsBehind(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return;
        SendAllWidgetsToBottom();
    }

    private static void SendAllWidgetsToBottom()
    {
        List<IntPtr> snapshot;
        lock (Sync)
        {
            PinnedHwnds.RemoveAll(h => !IsWindow(h));
            snapshot = [.. PinnedHwnds];
        }

        foreach (IntPtr h in snapshot)
        {
            SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
    }

    public static void MakeToolWindowOnly(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        long exStyle = GetWindowLongPtr64(hwnd, GWL_EXSTYLE).ToInt64();
        exStyle |= WS_EX_TOOLWINDOW;
        SetWindowLongPtr64(hwnd, GWL_EXSTYLE, new IntPtr(exStyle));
    }

    public static void SendToBottom(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero)
        {
            SetWindowPos(hwnd, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    public static void ShutdownHooks()
    {
        lock (Sync)
        {
            if (_foregroundHook != IntPtr.Zero)
            {
                UnhookWinEvent(_foregroundHook);
                _foregroundHook = IntPtr.Zero;
            }
            PinnedHwnds.Clear();
        }
    }

    public static void RebindAllToDesktopHost()
    {
        _cachedDesktopHost = IntPtr.Zero;
        IntPtr desktopHost = GetOrFindDesktopHostWindow();

        List<IntPtr> snapshot;
        lock (Sync)
        {
            PinnedHwnds.RemoveAll(h => !IsWindow(h));
            snapshot = [.. PinnedHwnds];
        }

        foreach (IntPtr h in snapshot)
        {
            if (desktopHost != IntPtr.Zero)
            {
                SetWindowLongPtr64(h, GWLP_HWNDPARENT, desktopHost);
            }
            if (IsIconic(h)) ShowWindow(h, SwShowNoActivate);
            SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
        }
    }

    private static IntPtr DesktopPinWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SYSCOMMAND && (wParam.ToInt32() & 0xFFF0) == SC_MINIMIZE)
        {
            handled = true;
            return IntPtr.Zero;
        }

        // Explorer.exe restarted: re-attach all desktop widgets to the new Progman and notify app to restore tray/taskbar
        if (WmTaskbarCreated != 0 && msg == WmTaskbarCreated)
        {
            long now = Environment.TickCount64;
            if (now - _lastExplorerRecoveryMs > 1200)
            {
                _lastExplorerRecoveryMs = now;
                RebindAllToDesktopHost();
                ExplorerRestarted?.Invoke();
            }
        }

        return IntPtr.Zero;
    }
}
