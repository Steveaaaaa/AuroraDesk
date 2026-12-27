using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuroraDesk.App.Helpers;
using AuroraDesk.Native;
using Color = System.Windows.Media.Color;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace AuroraDesk.App.Windows;

public partial class AudioVisualizerWindow : Window
{
    private const int BarCount = AudioSpectrumService.BandCount;
    private const double CanvasHeight = 76;
    private const double BarWidth = 5.0;
    private const double BarGap = 5.0;
    private const double PeakHeight = 2.5;

    private readonly AppController _controller;
    private readonly AudioSpectrumService _audio = new();
    private readonly Rectangle[] _bars = new Rectangle[BarCount];
    private readonly Rectangle[] _peaks = new Rectangle[BarCount];
    private readonly double[] _peakPositions = new double[BarCount];
    private readonly double[] _peakVelocities = new double[BarCount];
    private readonly float[] _bandBuffer = new float[BarCount];
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _trackTimer;
    private Action? _onConfigChanged;
    private bool _isHovering;
    private bool _hostVisible;
    private bool _pausedForFullscreen;

    public AudioVisualizerWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        if (!_controller.Config.AudioVisualizerPos.HasCustomPosition)
        {
            var wa = SystemParameters.WorkArea;
            _controller.Config.AudioVisualizerPos.Left = wa.Left + (wa.Width - Width) / 2;
            _controller.Config.AudioVisualizerPos.Top = wa.Bottom - Height - 10;
        }

        WidgetWindowHelper.ConfigureDesktopWidget(this, _controller.Config.AudioVisualizerPos, () => _controller.ConfigService.Save());
        BuildSpectrumBars();

        _renderTimer = new DispatcherTimer(DispatcherPriority.Render)
        {
            Interval = TimeSpan.FromMilliseconds(22) // ~45fps silky & low CPU
        };
        _renderTimer.Tick += (_, _) => RenderFrame();

        _trackTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
        _trackTimer.Tick += (_, _) => PollNowPlaying();

        _onConfigChanged = () => Dispatcher.Invoke(() =>
        {
            _audio.Sensitivity = (float)_controller.Config.AudioVisualizerSensitivity;
            ApplyBarBrushes();
            SyncLockCursor();
        });
        _controller.ConfigChanged += _onConfigChanged;

        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) StartCapture();
            else StopCapture();
        };

        Loaded += (_, _) =>
        {
            _audio.Sensitivity = (float)_controller.Config.AudioVisualizerSensitivity;
            ApplyBarBrushes();
            SyncLockCursor();
            if (IsVisible) StartCapture();
        };

        Closed += (_, _) =>
        {
            if (_onConfigChanged != null) _controller.ConfigChanged -= _onConfigChanged;
            StopCapture();
            _audio.Dispose();
        };
    }

    private void StartCapture()
    {
        _pausedForFullscreen = false;
        if (!FullscreenDetector.IsFullscreenOrAway())
        {
            _audio.Start();
            if (!_renderTimer.IsEnabled) _renderTimer.Start();
        }
        else
        {
            _pausedForFullscreen = true;
        }
        if (!_trackTimer.IsEnabled) _trackTimer.Start();
        PollNowPlaying();
    }

    private void StopCapture()
    {
        _pausedForFullscreen = false;
        _renderTimer.Stop();
        _trackTimer.Stop();
        _audio.Stop();
    }

    private void BuildSpectrumBars()
    {
        SpectrumCanvas.Children.Clear();
        double totalWidth = BarCount * BarWidth + (BarCount - 1) * BarGap;
        double startX = (SpectrumCanvas.Width - totalWidth) / 2;

        for (int i = 0; i < BarCount; i++)
        {
            double x = startX + i * (BarWidth + BarGap);
            var bar = new Rectangle
            {
                Width = BarWidth,
                Height = 2,
                RadiusX = 2.5,
                RadiusY = 2.5,
                Opacity = 0.92
            };
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, CanvasHeight - 2);
            SpectrumCanvas.Children.Add(bar);
            _bars[i] = bar;

            var peak = new Rectangle
            {
                Width = BarWidth,
                Height = PeakHeight,
                RadiusX = 1.25,
                RadiusY = 1.25,
                Fill = new SolidColorBrush(Color.FromArgb(220, 241, 245, 255)),
                Opacity = 0
            };
            Canvas.SetLeft(peak, x);
            Canvas.SetTop(peak, CanvasHeight - PeakHeight);
            SpectrumCanvas.Children.Add(peak);
            _peaks[i] = peak;
        }
    }

    private void ApplyBarBrushes()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);

        double barW = preset.SpectrumBarWidth;
        double barGap = preset.SpectrumBarGap;
        double barR = preset.SpectrumBarRadius;
        double totalWidth = BarCount * barW + (BarCount - 1) * barGap;
        double startX = (SpectrumCanvas.Width - totalWidth) / 2;

        var bottomCol = ThemeManager.ParseColor(preset.SpectrumBottomHex, "#8CA78BFA");
        var midCol = preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.Glass
            ? ThemeManager.ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex)
            : ThemeManager.ParseColor(preset.SpectrumMidHex, preset.DefaultAccentHex);
        var topCol = ThemeManager.ParseColor(preset.SpectrumTopHex, "#FAF4F7FF");
        var peakCol = ThemeManager.ParseColor(preset.SpectrumPeakHex, "#DCF1F5FF");

        var secondary = preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.Glass
            ? Color.FromRgb(
                (byte)Math.Clamp((midCol.R + 56) / 2, 0, 255),
                (byte)Math.Clamp((midCol.G + 189) / 2, 0, 255),
                (byte)Math.Clamp((midCol.B + 248) / 2, 0, 255))
            : midCol;

        var peakBrush = new SolidColorBrush(peakCol);
        peakBrush.Freeze();

        for (int i = 0; i < BarCount; i++)
        {
            double x = startX + i * (barW + barGap);
            _bars[i].Width = barW;
            _bars[i].RadiusX = barR;
            _bars[i].RadiusY = barR;
            Canvas.SetLeft(_bars[i], x);

            _peaks[i].Width = barW;
            _peaks[i].RadiusX = Math.Min(barR, PeakHeight / 2);
            _peaks[i].RadiusY = Math.Min(barR, PeakHeight / 2);
            _peaks[i].Fill = peakBrush;
            Canvas.SetLeft(_peaks[i], x);

            double t = i / (double)(BarCount - 1);
            var colMid = preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.Glass
                ? LerpColor(midCol, secondary, t)
                : midCol;

            var brush = new LinearGradientBrush
            {
                StartPoint = new System.Windows.Point(0, 1),
                EndPoint = new System.Windows.Point(0, 0)
            };
            brush.GradientStops.Add(new GradientStop(bottomCol, 0.0));
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(232, colMid.R, colMid.G, colMid.B), 0.56));
            brush.GradientStops.Add(new GradientStop(topCol, 1.0));
            brush.Freeze();
            _bars[i].Fill = brush;
        }

        // Style baseline, track text, and hover pill to match theme
        var accent = ThemeManager.ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex);
        var lineGrad = new LinearGradientBrush { StartPoint = new System.Windows.Point(0, 0), EndPoint = new System.Windows.Point(1, 0) };
        lineGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0));
        lineGrad.GradientStops.Add(new GradientStop(Color.FromArgb(185, accent.R, accent.G, accent.B), 0.5));
        lineGrad.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1));
        lineGrad.Freeze();
        BaselineBar.Background = lineGrad;

        TrackTitleText.FontFamily = ThemeManager.CreateFont(preset.TitleFont);
        TrackSubText.FontFamily = ThemeManager.CreateFont(preset.BodyFont);
        TrackTitleText.Foreground = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        TrackSubText.Foreground = ThemeManager.CreateBrush(preset.TextSecondaryHex);
        TrackShadow.Color = ThemeManager.ParseColor(preset.TextShadowHex, "#040610");

        MediaControlsPanel.CornerRadius = new CornerRadius(preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.TacticalHud ? 4 : 18);
        MediaControlsPanel.Background = preset.ChromeStyle == AuroraDesk.Core.Models.ThemeChromeStyle.SakuraCream
            ? ThemeManager.CreateBrush("#E8FFF5F8")
            : preset.IsLightTheme
                ? ThemeManager.CreateBrush("#E0F4EFE6")
                : ThemeManager.CreateBrush("#CC121626");
        MediaControlsPanel.BorderBrush = ThemeManager.CreateBrush(preset.BorderTopHex);
        PlayPauseBtn.Background = new SolidColorBrush(Color.FromArgb(160, accent.R, accent.G, accent.B));
        PlayPauseBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(210, accent.R, accent.G, accent.B));
    }

    private static Color LerpColor(Color a, Color b, double t) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));

    private void RenderFrame()
    {
        _audio.CopyBands(_bandBuffer);

        bool active = _audio.IsAudioActive;
        bool shouldShow = active || _isHovering;
        if (shouldShow != _hostVisible)
        {
            _hostVisible = shouldShow;
            AnimateOpacity(ContentHost, shouldShow ? 1.0 : 0.0, shouldShow ? 260 : 650);
        }

        if (!shouldShow && ContentHost.Opacity < 0.01) return;

        for (int i = 0; i < BarCount; i++)
        {
            // Subtle symmetric envelope so edges taper naturally while keeping real stereo-feel detail
            double edgeTaper = 0.72 + 0.28 * Math.Sin(Math.PI * i / (BarCount - 1));
            double value = _bandBuffer[i] * edgeTaper;
            double barHeight = Math.Max(2.0, value * (CanvasHeight - 8));

            _bars[i].Height = barHeight;
            Canvas.SetTop(_bars[i], CanvasHeight - barHeight);

            // Floating gravity peak cap
            if (barHeight >= _peakPositions[i])
            {
                _peakPositions[i] = barHeight;
                _peakVelocities[i] = 0;
            }
            else
            {
                _peakVelocities[i] += 0.26;
                _peakPositions[i] = Math.Max(barHeight, _peakPositions[i] - _peakVelocities[i]);
            }

            double peakY = Math.Max(0, CanvasHeight - _peakPositions[i] - PeakHeight - 2.5);
            Canvas.SetTop(_peaks[i], peakY);
            _peaks[i].Opacity = _peakPositions[i] > 5.0 ? 0.85 : 0.0;
        }
    }

    private void PollNowPlaying()
    {
        bool awayOrFullscreen = FullscreenDetector.IsFullscreenOrAway();
        if (awayOrFullscreen)
        {
            if (!_pausedForFullscreen)
            {
                _pausedForFullscreen = true;
                _renderTimer.Stop();
                _audio.Stop();
            }
            return;
        }
        if (_pausedForFullscreen)
        {
            _pausedForFullscreen = false;
            if (IsVisible)
            {
                _audio.Start();
                if (!_renderTimer.IsEnabled) _renderTimer.Start();
            }
        }

        var pids = _audio.GetActiveAudioProcessIds();
        var info = NowPlayingService.Detect(pids, _audio.IsAudioActive);
        if (info != null)
        {
            TrackTitleText.Text = info.Title;
            TrackSubText.Text = string.IsNullOrWhiteSpace(info.Artist)
                ? info.SourceApp
                : $"{info.Artist}  ·  {info.SourceApp}";
        }
        else if (_isHovering)
        {
            TrackTitleText.Text = "等待音乐播放";
            TrackSubText.Text = "支持网易云 · QQ音乐 · Spotify · 浏览器音频";
        }
        else
        {
            TrackTitleText.Text = "";
            TrackSubText.Text = "";
        }
    }

    private void Root_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovering = true;
        MediaControlsPanel.IsHitTestVisible = true;
        AnimateOpacity(TrackTextPanel, 0.12, 160);
        AnimateOpacity(MediaControlsPanel, 1.0, 180);
        PollNowPlaying();
    }

    private void Root_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isHovering = false;
        MediaControlsPanel.IsHitTestVisible = false;
        AnimateOpacity(MediaControlsPanel, 0.0, 200);
        AnimateOpacity(TrackTextPanel, 1.0, 220);
    }

    private static void AnimateOpacity(UIElement el, double to, int ms)
    {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void BtnPrev_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; NowPlayingService.SendPreviousTrack(); }
    private void BtnPlayPause_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; NowPlayingService.SendPlayPause(); }
    private void BtnNext_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; NowPlayingService.SendNextTrack(); }

    private void SyncLockCursor()
    {
        HoverFrame.Cursor = _controller.Config.LockWidgetPositions ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.SizeAll;
        HoverFrame.ToolTip = _controller.Config.LockWidgetPositions ? "位置已锁定 · 按住 Alt 可拖动" : "按住可自由拖动位置";
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        WidgetWindowHelper.EnableDragMove(
            this, e, _controller.Config.AudioVisualizerPos,
            () => _controller.ConfigService.Save(),
            _controller.Config.LockWidgetPositions);
    }
}
