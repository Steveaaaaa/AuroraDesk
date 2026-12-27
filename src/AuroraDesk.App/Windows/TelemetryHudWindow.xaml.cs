using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AuroraDesk.App.Helpers;
using AuroraDesk.Native;
using Color = System.Windows.Media.Color;

namespace AuroraDesk.App.Windows;

public partial class TelemetryHudWindow : Window
{
    private static readonly SolidColorBrush HighAlertBrush = CreateFrozen(Color.FromRgb(251, 113, 133));
    private static readonly SolidColorBrush WarmAlertBrush = CreateFrozen(Color.FromRgb(251, 191, 36));

    private readonly AppController _controller;
    private readonly HardwareTelemetryService _telemetry = new();
    private readonly DispatcherTimer _timer;
    private Action? _onConfigChanged;
    private SolidColorBrush _normalBarBrush = CreateFrozen(Color.FromRgb(56, 189, 248));
    private int _sampling;
    private volatile bool _closed;

    private static SolidColorBrush CreateFrozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    public TelemetryHudWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        if (!_controller.Config.TelemetryPos.HasCustomPosition)
        {
            var wa = SystemParameters.WorkArea;
            _controller.Config.TelemetryPos.Left = wa.Left + 24;
            _controller.Config.TelemetryPos.Top = wa.Bottom - Height - 14;
        }

        WidgetWindowHelper.ConfigureDesktopWidget(this, _controller.Config.TelemetryPos, () => _controller.ConfigService.Save());

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        _timer.Tick += (_, _) => UpdateMetrics();

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { UpdateMetrics(); _timer.Start(); }
            else _timer.Stop();
        };

        _onConfigChanged = () => Dispatcher.Invoke(ApplyTheme);
        _controller.ConfigChanged += _onConfigChanged;

        Loaded += (_, _) =>
        {
            ApplyTheme();
            if (IsVisible) { UpdateMetrics(); _timer.Start(); }
        };

        Closed += (_, _) =>
        {
            _closed = true;
            if (_onConfigChanged != null) _controller.ConfigChanged -= _onConfigChanged;
            _timer.Stop();
            _telemetry.Dispose();
        };
    }

    public void NotifySystemResumed()
    {
        _ = Task.Run(() => _telemetry.ResetBaselines());
        if (IsVisible) UpdateMetrics();
    }

    private void UpdateMetrics()
    {
        if (_closed || FullscreenDetector.IsFullscreenOrAway()) return;
        if (Interlocked.CompareExchange(ref _sampling, 1, 0) != 0) return;

        _ = Task.Run(() =>
        {
            try
            {
                if (_closed) return;
                var snap = _telemetry.Sample();
                if (_closed) return;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (!_closed) RenderSnapshot(snap);
                }));
            }
            catch { }
            finally
            {
                Volatile.Write(ref _sampling, 0);
            }
        });
    }

    private void RenderSnapshot(HardwareTelemetrySnapshot snap)
    {

        CpuValueText.Text = $"{snap.CpuPercent}%";
        CpuTempText.Text = snap.CpuTempC.HasValue ? $"{snap.CpuTempC.Value}°C" : "";
        SetBar(CpuBar, snap.CpuPercent / 100.0, snap.CpuPercent, snap.CpuTempC);

        if (snap.GpuTempC.HasValue || snap.GpuPercent.HasValue)
        {
            GpuLabelText.Text = "GPU";
            GpuMainText.Text = snap.GpuTempC.HasValue ? $"{snap.GpuTempC.Value}°C" : $"{snap.GpuPercent}%";
            GpuUtilText.Text = snap.GpuPercent.HasValue && snap.GpuTempC.HasValue ? $"{snap.GpuPercent}%" : "";
            double ratio = snap.GpuPercent.HasValue ? snap.GpuPercent.Value / 100.0 : Math.Clamp((snap.GpuTempC ?? 40) / 95.0, 0, 1);
            SetBar(GpuBar, ratio, snap.GpuPercent ?? 0, snap.GpuTempC);
        }
        else
        {
            GpuLabelText.Text = "DISK";
            GpuMainText.Text = $"{snap.SystemDriveFreeGb}G";
            GpuUtilText.Text = "可用";
            double usedRatio = snap.SystemDriveTotalGb > 0
                ? 1.0 - (double)snap.SystemDriveFreeGb / snap.SystemDriveTotalGb
                : 0.4;
            SetBar(GpuBar, usedRatio, (int)(usedRatio * 100), null);
        }

        MemValueText.Text = $"{snap.MemoryPercent}%";
        MemGbText.Text = $"{snap.MemoryUsedGb:0.0}G";
        SetBar(MemBar, snap.MemoryPercent / 100.0, snap.MemoryPercent, null);

        NetDownText.Text = $"↓ {HardwareTelemetryService.FormatSpeed(snap.NetDownBytesPerSec)}";
        NetUpText.Text = $"↑ {HardwareTelemetryService.FormatSpeed(snap.NetUpBytesPerSec)}";

        string gpuDetail = !string.IsNullOrWhiteSpace(snap.GpuName)
            ? (snap.GpuMemUsedGb.HasValue && snap.GpuMemTotalGb.HasValue
                ? $"{ShortGpuName(snap.GpuName)} · 显存 {snap.GpuMemUsedGb:0.1}/{snap.GpuMemTotalGb:0.0}G"
                : ShortGpuName(snap.GpuName))
            : $"内存 {snap.MemoryUsedGb:0.1}/{snap.MemoryTotalGb:0.0}G";

        DetailLineText.Text = $"{gpuDetail}  ·  系统盘余 {snap.SystemDriveFreeGb}G";
    }

    private static string ShortGpuName(string raw) =>
        raw.Replace("NVIDIA GeForce ", "", StringComparison.OrdinalIgnoreCase)
           .Replace("AMD Radeon ", "", StringComparison.OrdinalIgnoreCase)
           .Trim();

    private void SetBar(System.Windows.Controls.Border bar, double ratio, int percent, int? tempC)
    {
        double trackWidth = bar.Parent is System.Windows.Controls.Grid g && g.ActualWidth > 10 ? g.ActualWidth : 64;
        bar.Width = Math.Max(3, Math.Clamp(ratio, 0, 1) * trackWidth);

        if (tempC is >= 80 || percent >= 85)
            bar.Background = HighAlertBrush;
        else if (tempC is >= 68 || percent >= 65)
            bar.Background = WarmAlertBrush;
        else
            bar.Background = _normalBarBrush;
    }

    private void Root_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var preset = ThemeManager.GetActive(_controller.Config);
        if (preset.ChromeStyle != AuroraDesk.Core.Models.ThemeChromeStyle.TacticalHud)
        {
            HoverFrame.BorderBrush = ThemeManager.CreateBrush(preset.BorderMidHex);
        }
        AnimateOpacity(DetailLineText, 0.96, 180);
    }

    private void Root_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        var preset = ThemeManager.GetActive(_controller.Config);
        if (preset.ChromeStyle != AuroraDesk.Core.Models.ThemeChromeStyle.TacticalHud)
        {
            HoverFrame.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }
        AnimateOpacity(DetailLineText, 0.0, 220);
    }

    private static void AnimateOpacity(UIElement el, double to, int ms)
    {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void ApplyTheme()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);
        _normalBarBrush = CreateFrozen(ThemeManager.ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex));
        var monoFont = ThemeManager.CreateFont(preset.MonoFont);
        var primaryBrush = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        var secondaryBrush = ThemeManager.CreateBrush(preset.TextSecondaryHex);
        var dividerBrush = ThemeManager.CreateBrush(preset.InnerRuleHex);
        var trackBrush = preset.IsLightTheme
            ? new SolidColorBrush(Color.FromArgb(46, 70, 49, 59))
            : new SolidColorBrush(Color.FromArgb(66, 255, 255, 255));
        double barH = 2.5;
        double barR = preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.TacticalHud ? 0.5 : 1.25;

        foreach (var lbl in new[] { CpuLabelText, GpuLabelText, MemLabelText, NetLabelText })
        {
            lbl.FontFamily = monoFont;
            lbl.Foreground = secondaryBrush;
        }
        foreach (var val in new[] { CpuValueText, GpuMainText, MemValueText, NetDownText })
        {
            val.FontFamily = monoFont;
            val.Foreground = primaryBrush;
        }
        foreach (var sub in new[] { CpuTempText, GpuUtilText, MemGbText, NetUpText })
        {
            sub.FontFamily = monoFont;
            sub.Foreground = secondaryBrush;
        }
        DetailLineText.Foreground = primaryBrush;
        DetailLineText.FontFamily = ThemeManager.CreateFont(preset.BodyFont);

        var shadowCol = ThemeManager.ParseColor(preset.TextShadowHex, "#040610");
        MetricsShadow.Color = shadowCol;
        DetailShadow.Color = shadowCol;

        foreach (var div in new[] { Div1, Div2, Div3 }) div.Background = dividerBrush;
        foreach (var tg in new[] { CpuTrackGrid, GpuTrackGrid, MemTrackGrid }) tg.Height = barH;
        foreach (var tr in new[] { CpuTrack, GpuTrack, MemTrack }) { tr.Background = trackBrush; tr.CornerRadius = new CornerRadius(barR); }
        foreach (var br in new[] { CpuBar, GpuBar, MemBar }) br.CornerRadius = new CornerRadius(barR);

        HoverFrame.CornerRadius = new CornerRadius(preset.WindowCornerRadius);
        if (preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.TacticalHud)
        {
            HoverFrame.Background = ThemeManager.CreatePanelBackground(cfg, 0.54);
            HoverFrame.BorderBrush = ThemeManager.CreateBrush(preset.BorderMidHex);
        }
        else if (preset.IsLightTheme)
        {
            var baseCol = ThemeManager.ParseColor(preset.PanelBaseHex, "#F4EFE6");
            var rad = new RadialGradientBrush
            {
                Center = new System.Windows.Point(0.5, 0.48),
                GradientOrigin = new System.Windows.Point(0.5, 0.48),
                RadiusX = 0.49,
                RadiusY = 0.49
            };
            rad.GradientStops.Add(new GradientStop(Color.FromArgb(165, baseCol.R, baseCol.G, baseCol.B), 0.0));
            rad.GradientStops.Add(new GradientStop(Color.FromArgb(95, baseCol.R, baseCol.G, baseCol.B), 0.55));
            rad.GradientStops.Add(new GradientStop(Color.FromArgb(2, baseCol.R, baseCol.G, baseCol.B), 1.0));
            HoverFrame.Background = rad;
            HoverFrame.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }
        else
        {
            var rad = new RadialGradientBrush
            {
                Center = new System.Windows.Point(0.5, 0.48),
                GradientOrigin = new System.Windows.Point(0.5, 0.48),
                RadiusX = 0.49,
                RadiusY = 0.49
            };
            rad.GradientStops.Add(new GradientStop(Color.FromArgb(98, 11, 14, 26), 0.0));
            rad.GradientStops.Add(new GradientStop(Color.FromArgb(52, 11, 14, 26), 0.55));
            rad.GradientStops.Add(new GradientStop(Color.FromArgb(2, 11, 14, 26), 1.0));
            HoverFrame.Background = rad;
            HoverFrame.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }

        SyncLockCursor();
    }

    private void SyncLockCursor()
    {
        HoverFrame.Cursor = _controller.Config.LockWidgetPositions ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.SizeAll;
        HoverFrame.ToolTip = _controller.Config.LockWidgetPositions ? "位置已锁定 · 按住 Alt 可拖动" : "按住可自由拖动位置";
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        WidgetWindowHelper.EnableDragMove(
            this, e, _controller.Config.TelemetryPos,
            () => _controller.ConfigService.Save(),
            _controller.Config.LockWidgetPositions);
    }
}
