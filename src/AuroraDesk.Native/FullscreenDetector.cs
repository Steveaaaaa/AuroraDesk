using System.Runtime.InteropServices;

namespace AuroraDesk.Native;

/// <summary>
/// Lightweight Win32 query to detect full-screen games, full-screen media playback,
/// screensaver, or locked workstation so background widgets can pause sampling &amp; save CPU/battery.
/// </summary>
public static class FullscreenDetector
{
    private const int QunsNotPresent = 1;
    private const int QunsBusy = 2;
    private const int QunsRunningD3dFullScreen = 3;
    private const int QunsPresentationMode = 4;

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int pquns);

    public static bool IsFullscreenOrAway()
    {
        try
        {
            if (SHQueryUserNotificationState(out int state) == 0)
            {
                return state is QunsNotPresent or QunsBusy or QunsRunningD3dFullScreen or QunsPresentationMode;
            }
        }
        catch { }
        return false;
    }
}