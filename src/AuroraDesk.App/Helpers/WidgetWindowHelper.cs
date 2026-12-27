using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AuroraDesk.Core.Models;
using AuroraDesk.Native;
using Microsoft.Win32;

namespace AuroraDesk.App.Helpers;

public static class WidgetWindowHelper
{
    public static void ConfigureDesktopWidget(Window win, WindowPos savedPos, Action onPositionSaved)
    {
        win.WindowStyle = WindowStyle.None;
        win.ResizeMode = ResizeMode.NoResize;
        win.ShowInTaskbar = false;
        win.AllowsTransparency = true;
        win.Background = System.Windows.Media.Brushes.Transparent;
        win.UseLayoutRounding = true;
        win.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(win, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(win, TextRenderingMode.Grayscale);
        RenderOptions.SetBitmapScalingMode(win, BitmapScalingMode.HighQuality);

        win.Left = savedPos.Left;
        win.Top = savedPos.Top;

        win.SourceInitialized += (_, _) =>
        {
            DesktopWindowPin.PinToDesktopLayer(win);
            ClampToWorkArea(win);
        };

        win.Loaded += (_, _) =>
        {
            DwmBlurHelper.EnableDesktopGlass(win, 16);
            ClampToWorkArea(win);
        };

        win.DpiChanged += (_, _) => ClampToWorkArea(win);

        EventHandler onDisplayChanged = (_, _) =>
        {
            win.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (win.IsLoaded) ClampToWorkArea(win);
            }));
        };
        SystemEvents.DisplaySettingsChanged += onDisplayChanged;
        win.Closed += (_, _) => SystemEvents.DisplaySettingsChanged -= onDisplayChanged;
    }

    public static void EnableDragMove(
        Window win,
        MouseButtonEventArgs e,
        WindowPos savedPos,
        Action onPositionSaved,
        bool isLocked = false)
    {
        if (e.ButtonState != MouseButtonState.Pressed) return;
        if (isLocked && !Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;

        double beforeLeft = win.Left;
        double beforeTop = win.Top;
        try
        {
            win.DragMove();
            if (Math.Abs(win.Left - beforeLeft) > 0.5 || Math.Abs(win.Top - beforeTop) > 0.5)
            {
                SnapToEdges(win);
                savedPos.Left = win.Left;
                savedPos.Top = win.Top;
                savedPos.HasCustomPosition = true;
                onPositionSaved();
            }
        }
        catch { }
    }

    public static void ClampToWorkArea(Window win)
    {
        Rect wa = GetWorkAreaForWindow(win);
        if (wa.Width <= 0 || wa.Height <= 0) return;

        double w = win.ActualWidth > 0 ? win.ActualWidth : (double.IsNaN(win.Width) ? 0 : win.Width);
        double h = win.ActualHeight > 0 ? win.ActualHeight : (double.IsNaN(win.Height) ? 0 : win.Height);

        if (win.Left < wa.Left + 8) win.Left = wa.Left + 16;
        if (win.Top < wa.Top + 8) win.Top = wa.Top + 16;
        if (w > 0 && win.Left + w > wa.Right - 8) win.Left = Math.Max(wa.Left + 12, wa.Right - w - 16);
        if (h > 0 && win.Top + h > wa.Bottom - 8) win.Top = Math.Max(wa.Top + 12, wa.Bottom - h - 14);
    }

    private static Rect GetWorkAreaForWindow(Window win)
    {
        try
        {
            var source = PresentationSource.FromVisual(win);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            if (dpiX <= 0) dpiX = 1.0;
            if (dpiY <= 0) dpiY = 1.0;

            double w = win.ActualWidth > 0 ? win.ActualWidth : (double.IsNaN(win.Width) ? 200 : win.Width);
            double h = win.ActualHeight > 0 ? win.ActualHeight : (double.IsNaN(win.Height) ? 150 : win.Height);
            var centerPx = new System.Drawing.Point(
                (int)Math.Round((win.Left + w / 2.0) * dpiX),
                (int)Math.Round((win.Top + h / 2.0) * dpiY));

            foreach (var scr in System.Windows.Forms.Screen.AllScreens)
            {
                if (scr.Bounds.Contains(centerPx))
                {
                    var b = scr.WorkingArea;
                    return new Rect(b.Left / dpiX, b.Top / dpiY, b.Width / dpiX, b.Height / dpiY);
                }
            }
        }
        catch { }

        return SystemParameters.WorkArea;
    }

    private static void SnapToEdges(Window win)
    {
        var wa = SystemParameters.WorkArea;
        const double snapDist = 18;
        if (Math.Abs(win.Left - (wa.Left + 20)) < snapDist) win.Left = wa.Left + 20;
        if (Math.Abs((win.Left + win.Width) - (wa.Right - 24)) < snapDist) win.Left = wa.Right - win.Width - 24;
        if (Math.Abs(win.Top - (wa.Top + 28)) < snapDist) win.Top = wa.Top + 28;
    }

    public static SolidColorBrush CreateGlassTint(double opacity, string? tintHex = null)
    {
        byte alpha = (byte)Math.Clamp((int)(opacity * 255), 35, 225);
        System.Windows.Media.Color baseColor = System.Windows.Media.Color.FromRgb(14, 14, 24);
        if (!string.IsNullOrWhiteSpace(tintHex))
        {
            try
            {
                var c = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(tintHex);
                baseColor = System.Windows.Media.Color.FromRgb(
                    (byte)(12 + c.R * 0.05),
                    (byte)(12 + c.G * 0.05),
                    (byte)(20 + c.B * 0.05));
            }
            catch { }
        }
        return new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));
    }

    public static SolidColorBrush ParseBrush(string hex, string fallback = "#A78BFA")
    {
        try
        {
            return new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex));
        }
        catch
        {
            return new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(fallback));
        }
    }
}
