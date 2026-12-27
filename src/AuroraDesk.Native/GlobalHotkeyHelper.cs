using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AuroraDesk.Native;

public sealed class GlobalHotkeyHelper : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;

    public static IReadOnlyList<string> PresetHotkeys { get; } =
    [
        "Alt+Space",
        "Ctrl+Space",
        "Alt+Q",
        "Alt+S",
        "Ctrl+Alt+Space",
        "Ctrl+Shift+Space"
    ];

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private readonly int _hotkeyId = 9001;
    private Action? _callback;
    private bool _registered;

    public string ActiveHotkey { get; private set; } = "Alt+Space";
    public bool IsRegistered => _registered;

    public static bool TryParseHotkey(string? spec, out uint modifiers, out uint vk, out string canonical)
    {
        modifiers = 0;
        vk = 0;
        canonical = "Alt+Space";
        if (string.IsNullOrWhiteSpace(spec)) return false;

        var parts = spec.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) return false;

        bool hasCtrl = false, hasAlt = false, hasShift = false, hasWin = false;
        string? keyToken = null;

        foreach (string raw in parts)
        {
            string p = raw.ToUpperInvariant();
            switch (p)
            {
                case "CTRL":
                case "CONTROL":
                    hasCtrl = true;
                    modifiers |= MOD_CONTROL;
                    break;
                case "ALT":
                    hasAlt = true;
                    modifiers |= MOD_ALT;
                    break;
                case "SHIFT":
                    hasShift = true;
                    modifiers |= MOD_SHIFT;
                    break;
                case "WIN":
                    hasWin = true;
                    modifiers |= MOD_WIN;
                    break;
                default:
                    if (keyToken != null) return false;
                    keyToken = p;
                    break;
            }
        }

        if (modifiers == 0 || string.IsNullOrEmpty(keyToken)) return false;

        if (keyToken == "SPACE") vk = 0x20;
        else if (keyToken.Length == 1 && keyToken[0] is >= 'A' and <= 'Z') vk = keyToken[0];
        else if (keyToken.Length == 1 && keyToken[0] is >= '0' and <= '9') vk = keyToken[0];
        else if (keyToken.StartsWith('F') && int.TryParse(keyToken[1..], out int fn) && fn is >= 1 and <= 12) vk = (uint)(0x6F + fn);
        else return false;

        var names = new List<string>(4);
        if (hasCtrl) names.Add("Ctrl");
        if (hasAlt) names.Add("Alt");
        if (hasShift) names.Add("Shift");
        if (hasWin) names.Add("Win");
        names.Add(keyToken == "SPACE" ? "Space" : keyToken);
        canonical = string.Join("+", names);
        return true;
    }

    public bool Register(Window ownerWindow, string hotkeySpec, Action onPressed)
    {
        _callback = onPressed;
        var hwnd = new WindowInteropHelper(ownerWindow).Handle;
        if (hwnd == IntPtr.Zero) return false;

        if (!TryParseHotkey(hotkeySpec, out uint mod, out uint vk, out string canonical))
        {
            TryParseHotkey("Alt+Space", out mod, out vk, out canonical);
        }

        if (_source == null)
        {
            _source = HwndSource.FromHwnd(hwnd);
            _source?.AddHook(WndProc);
        }
        else if (_registered)
        {
            UnregisterHotKey(_source.Handle, _hotkeyId);
            _registered = false;
        }

        ActiveHotkey = canonical;
        _registered = RegisterHotKey(hwnd, _hotkeyId, mod | MOD_NOREPEAT, vk);
        return _registered;
    }

    public bool RegisterAltSpace(Window ownerWindow, Action onPressed) => Register(ownerWindow, "Alt+Space", onPressed);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == _hotkeyId)
        {
            _callback?.Invoke();
            handled = true;
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_source != null && _source.Handle != IntPtr.Zero)
        {
            if (_registered) UnregisterHotKey(_source.Handle, _hotkeyId);
            _source.RemoveHook(WndProc);
        }
        _registered = false;
        _source = null;
    }
}