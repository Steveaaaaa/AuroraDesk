using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace AuroraDesk.Native;

public sealed record NowPlayingInfo(string Title, string Artist, string SourceApp, bool IsActive);

/// <summary>
/// Detects the currently playing track across mainstream Chinese &amp; international music players
/// (NetEase Cloud Music, QQ Music, KuGou, KuWo, Spotify, Apple Music, LX Music, YesPlayMusic, browsers)
/// using active WASAPI audio session PIDs + window title inspection, and sends native media keys.
/// Zero external packages, zero hooks.
/// </summary>
public static class NowPlayingService
{
    private const byte VkMediaNextTrack = 0xB0;
    private const byte VkMediaPrevTrack = 0xB1;
    private const byte VkMediaPlayPause = 0xB3;
    private const uint KeyEventFKeyUp = 0x0002;

    private static readonly Dictionary<string, string> KnownPlayers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cloudmusic"] = "网易云音乐",
        ["QQMusic"] = "QQ 音乐",
        ["KuGou"] = "酷狗音乐",
        ["kwmusic"] = "酷我音乐",
        ["Spotify"] = "Spotify",
        ["AppleMusic"] = "Apple Music",
        ["lx-music-desktop"] = "落雪音乐",
        ["YesPlayMusic"] = "YesPlayMusic",
        ["foobar2000"] = "foobar2000",
        ["MusicBee"] = "MusicBee",
        ["AIMP"] = "AIMP",
        ["PotPlayerMini64"] = "PotPlayer",
        ["PotPlayerMini"] = "PotPlayer",
        ["msedge"] = "Edge",
        ["chrome"] = "Chrome",
        ["firefox"] = "Firefox",
        ["brave"] = "Brave"
    };

    private static readonly string[] IgnoredTitles =
    [
        "网易云音乐", "QQ音乐", "QQ 音乐", "酷狗音乐", "酷我音乐", "Spotify", "Spotify Free", "Spotify Premium",
        "Apple Music", "洛雪音乐助手", "YesPlayMusic", "新标签页", "New Tab", "Microsoft​ Edge", "Google Chrome"
    ];

    private static readonly string[] SuffixesToStrip =
    [
        " - 网易云音乐", " - QQ音乐", " - 酷狗音乐", " - 酷我音乐", " - Spotify",
        " - YouTube Music", " - YouTube", " - 哔哩哔哩", "_哔哩哔哩_bilibili",
        " - Google Chrome", " - Microsoft​ Edge", " - Microsoft Edge", " - Mozilla Firefox", " - Brave",
        " - PotPlayer", " - foobar2000", " - MusicBee", " - AIMP"
    ];

    public static NowPlayingInfo? Detect(IReadOnlyList<uint> activeAudioPids, bool audioActive)
    {
        var activePidSet = new HashSet<uint>(activeAudioPids);

        // 1. Prefer processes that are actively outputting audio right now
        if (activePidSet.Count > 0)
        {
            var foundActive = ScanMatchingProcesses(activePidSet, onlyKnownPlayers: false);
            if (foundActive != null) return foundActive with { IsActive = audioActive };
        }

        // 2. Fall back to known running desktop music players (e.g. just paused or minimized to tray)
        var known = ScanMatchingProcesses(null, onlyKnownPlayers: true);
        return known != null ? known with { IsActive = audioActive } : null;
    }

    public static void SendPlayPause() => SendMediaKey(VkMediaPlayPause);
    public static void SendNextTrack() => SendMediaKey(VkMediaNextTrack);
    public static void SendPreviousTrack() => SendMediaKey(VkMediaPrevTrack);

    private static void SendMediaKey(byte vk)
    {
        keybd_event(vk, 0, 0, UIntPtr.Zero);
        keybd_event(vk, 0, KeyEventFKeyUp, UIntPtr.Zero);
    }

    private static NowPlayingInfo? ScanMatchingProcesses(HashSet<uint>? pidFilter, bool onlyKnownPlayers)
    {
        var windowTitlesByPid = CollectWindowTitles(pidFilter);
        NowPlayingInfo? browserCandidate = null;

        foreach (var (pid, titles) in windowTitlesByPid)
        {
            string procName;
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                procName = proc.ProcessName;
            }
            catch { continue; }

            bool isKnown = KnownPlayers.TryGetValue(procName, out string? friendlyApp);
            if (onlyKnownPlayers && !isKnown) continue;

            // Avoid matching browsers during fallback when they are not actively emitting audio
            bool isBrowser = procName is "msedge" or "chrome" or "firefox" or "brave";
            if (onlyKnownPlayers && isBrowser) continue;

            foreach (string rawTitle in titles)
            {
                if (TryParseTrackTitle(rawTitle, friendlyApp ?? procName, out var parsed))
                {
                    if (!isBrowser) return parsed;
                    browserCandidate ??= parsed;
                }
            }
        }

        return browserCandidate;
    }

    private static Dictionary<uint, List<string>> CollectWindowTitles(HashSet<uint>? pidFilter)
    {
        var map = new Dictionary<uint, List<string>>();
        var sb = new StringBuilder(256);

        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || (pidFilter != null && !pidFilter.Contains(pid))) return true;

            int len = GetWindowTextLengthW(hwnd);
            if (len <= 1 || len > 240) return true;

            sb.Clear();
            GetWindowTextW(hwnd, sb, sb.Capacity);
            string title = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(title)) return true;

            if (!map.TryGetValue(pid, out var list)) map[pid] = list = [];
            list.Add(title);
            return true;
        }, IntPtr.Zero);

        return map;
    }

    public static bool TryParseTrackTitle(string rawTitle, string sourceApp, out NowPlayingInfo info)
    {
        info = new NowPlayingInfo("", "", sourceApp, false);
        string cleaned = rawTitle.Trim();
        if (cleaned.Length < 2) return false;

        foreach (string suffix in SuffixesToStrip)
        {
            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^suffix.Length].Trim();
            }
        }

        // Strip leading browser/tab audio indicator symbols if present
        cleaned = cleaned.TrimStart('▶', '⏸', '♪', '♫', ' ');
        if (cleaned.Length < 2 || IgnoredTitles.Any(t => string.Equals(t, cleaned, StringComparison.OrdinalIgnoreCase)))
            return false;

        // Ignore generic OS helper windows
        if (cleaned is "Default IME" or "MSCTFIME UI" or "GDI+ Window" or "桌面歌词" or "迷你模式")
            return false;

        string title = cleaned;
        string artist = "";
        int sepIdx = cleaned.IndexOf(" - ", StringComparison.Ordinal);
        if (sepIdx > 0 && sepIdx + 3 < cleaned.Length)
        {
            title = cleaned[..sepIdx].Trim();
            artist = cleaned[(sepIdx + 3)..].Trim();
        }
        else
        {
            int dashIdx = cleaned.IndexOf(" — ", StringComparison.Ordinal);
            if (dashIdx > 0 && dashIdx + 3 < cleaned.Length)
            {
                title = cleaned[..dashIdx].Trim();
                artist = cleaned[(dashIdx + 3)..].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(title)) return false;
        info = new NowPlayingInfo(title, artist, sourceApp, true);
        return true;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
