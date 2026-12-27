using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Models;
using AuroraDesk.Core.Services;

namespace AuroraDesk.App.Windows;

public partial class ClockWeatherWindow : Window
{
    private readonly AppController _controller;
    private readonly WeatherService _weatherService = new();
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _weatherTimer;
    private readonly DispatcherTimer _retryTimer;
    private CancellationTokenSource? _fetchCts;
    private Action? _onConfigChanged;
    private string _lastLocationKey = "";
    private int _retryCount;

    public ClockWeatherWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        if (!_controller.Config.ClockWeatherPos.HasCustomPosition)
        {
            var wa = SystemParameters.WorkArea;
            _controller.Config.ClockWeatherPos.Left = wa.Left + (wa.Width - Width) / 2;
            _controller.Config.ClockWeatherPos.Top = wa.Top + 44;
        }

        WidgetWindowHelper.ConfigureDesktopWidget(this, _controller.Config.ClockWeatherPos, () => _controller.ConfigService.Save());

        _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clockTimer.Tick += (_, _) => UpdateClock();

        _weatherTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(30) };
        _weatherTimer.Tick += (_, _) => _ = RefreshWeatherAsync();

        _retryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _retryTimer.Tick += (_, _) =>
        {
            _retryTimer.Stop();
            _ = RefreshWeatherAsync();
        };

        _onConfigChanged = () => Dispatcher.Invoke(() =>
        {
            ApplyAccent();
            string key = BuildLocationKey();
            if (!string.Equals(key, _lastLocationKey, StringComparison.OrdinalIgnoreCase))
            {
                _retryCount = 0;
                _ = RefreshWeatherAsync();
            }
        });
        _controller.ConfigChanged += _onConfigChanged;

        Loaded += (_, _) =>
        {
            ApplyAccent();
            UpdateClock();
            _clockTimer.Start();
            _weatherTimer.Start();
            _ = RefreshWeatherAsync();
        };

        Closed += (_, _) =>
        {
            if (_onConfigChanged != null) _controller.ConfigChanged -= _onConfigChanged;
            _clockTimer.Stop();
            _weatherTimer.Stop();
            _retryTimer.Stop();
            _fetchCts?.Cancel();
            _fetchCts?.Dispose();
        };
    }

    public void ScheduleResumeRefresh()
    {
        _retryCount = 0;
        _retryTimer.Stop();
        _retryTimer.Interval = TimeSpan.FromSeconds(3.5);
        _retryTimer.Start();
    }

    private string BuildLocationKey()
    {
        var c = _controller.Config;
        return $"{c.WeatherUseAutoLocation}|{c.WeatherCountryCode}|{c.WeatherCity}|{c.WeatherLatitude:F3}|{c.WeatherLongitude:F3}";
    }

    private void ApplyAccent()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);
        var displayFont = ThemeManager.CreateFont(preset.DisplayFont);
        var titleFont = ThemeManager.CreateFont(preset.TitleFont);
        var bodyFont = ThemeManager.CreateFont(preset.BodyFont);
        var accentBrush = ThemeManager.CreateBrush(cfg.AccentColorHex, preset.DefaultAccentHex);

        HourText.FontFamily = displayFont;
        MinuteText.FontFamily = displayFont;
        ColonText.FontFamily = displayFont;
        ColonText.Foreground = accentBrush;

        DateLineText.FontFamily = preset.ChromeStyle == ThemeChromeStyle.TacticalHud ? ThemeManager.CreateFont(preset.MonoFont) : titleFont;
        WeatherPrimaryText.FontFamily = preset.ChromeStyle == ThemeChromeStyle.TacticalHud ? ThemeManager.CreateFont(preset.MonoFont) : bodyFont;
        WeatherDetailText.FontFamily = bodyFont;

        ClockOrnamentTop.Children.Clear();
        ClockOrnamentBottom.Children.Clear();
        ClockOrnamentTop.Visibility = Visibility.Collapsed;
        ClockOrnamentBottom.Visibility = Visibility.Collapsed;

        var shadowCol = ThemeManager.ParseColor(preset.TextShadowHex, "#060812");
        DateShadow.Color = shadowCol;
        TimeShadow.Color = shadowCol;
        WeatherShadow.Color = shadowCol;
        DetailShadow.Color = shadowCol;
        TimeShadow.BlurRadius = preset.IsLightTheme ? 14 : 20;
        TimeShadow.Opacity = preset.IsLightTheme ? 0.92 : 0.72;

        switch (preset.ChromeStyle)
        {
            case ThemeChromeStyle.SakuraCream:
                HourText.FontSize = 66;
                MinuteText.FontSize = 66;
                ColonText.FontSize = 56;
                HourText.FontWeight = FontWeights.SemiBold;
                MinuteText.FontWeight = FontWeights.Light;
                HourText.Foreground = ThemeManager.CreateBrush("#4D3240");
                MinuteText.Foreground = ThemeManager.CreateBrush("#7A5265");
                DateLineText.Foreground = ThemeManager.CreateBrush("#6A4758");
                WeatherPrimaryText.Foreground = ThemeManager.CreateBrush("#523644");
                WeatherDetailText.Foreground = ThemeManager.CreateBrush("#866072");
                break;

            case ThemeChromeStyle.StarlightLilac:
                HourText.FontSize = 68;
                MinuteText.FontSize = 68;
                ColonText.FontSize = 56;
                HourText.FontWeight = FontWeights.Light;
                MinuteText.FontWeight = FontWeights.ExtraLight;
                HourText.Foreground = ThemeManager.CreateBrush("#FFF8FE");
                MinuteText.Foreground = ThemeManager.CreateBrush("#F3D8FA");
                DateLineText.Foreground = ThemeManager.CreateBrush("#F5D8EE");
                WeatherPrimaryText.Foreground = ThemeManager.CreateBrush("#FDF2FB");
                WeatherDetailText.Foreground = ThemeManager.CreateBrush("#D8BEDE");
                break;

            case ThemeChromeStyle.InkPaper:
                HourText.FontSize = 66;
                MinuteText.FontSize = 66;
                ColonText.FontSize = 54;
                HourText.FontWeight = FontWeights.SemiBold;
                MinuteText.FontWeight = FontWeights.Normal;
                HourText.Foreground = ThemeManager.CreateBrush("#1A1C1F");
                MinuteText.Foreground = ThemeManager.CreateBrush("#34383E");
                DateLineText.Foreground = ThemeManager.CreateBrush("#26292E");
                WeatherPrimaryText.Foreground = ThemeManager.CreateBrush("#1F2226");
                WeatherDetailText.Foreground = ThemeManager.CreateBrush("#484D54");
                break;

            case ThemeChromeStyle.TacticalHud:
                HourText.FontSize = 64;
                MinuteText.FontSize = 64;
                ColonText.FontSize = 54;
                HourText.FontWeight = FontWeights.Bold;
                MinuteText.FontWeight = FontWeights.SemiBold;
                HourText.Foreground = ThemeManager.CreateBrush("#EAF8FF");
                MinuteText.Foreground = ThemeManager.CreateBrush("#9ED8F5");
                DateLineText.Foreground = accentBrush;
                WeatherPrimaryText.Foreground = ThemeManager.CreateBrush("#DCEEFB");
                WeatherDetailText.Foreground = ThemeManager.CreateBrush("#90B6CE");
                BuildTacticalClockRule(ClockOrnamentBottom, 210, cfg.AccentColorHex);
                ClockOrnamentBottom.Visibility = Visibility.Visible;
                break;

            default:
                HourText.FontSize = 66;
                MinuteText.FontSize = 66;
                ColonText.FontSize = 58;
                HourText.FontWeight = FontWeights.SemiBold;
                MinuteText.FontWeight = FontWeights.ExtraLight;
                HourText.Foreground = ThemeManager.CreateBrush("#FFFFFF");
                MinuteText.Foreground = ThemeManager.CreateBrush("#F1F5FF");
                DateLineText.Foreground = ThemeManager.CreateBrush("#DCE7F9");
                WeatherPrimaryText.Foreground = ThemeManager.CreateBrush("#EEF4FF");
                WeatherDetailText.Foreground = ThemeManager.CreateBrush("#B8C8E6");
                break;
        }

        BtnRefresh.Background = preset.IsLightTheme
            ? ThemeManager.CreateBrush("#CCF8EEF2")
            : ThemeManager.CreateBrush("#2A0F1324");
        BtnRefreshIcon.Foreground = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        HoverFrame.Cursor = cfg.LockWidgetPositions ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.SizeAll;
        HoverFrame.ToolTip = cfg.LockWidgetPositions ? "位置已锁定 · 按住 Alt 可拖动" : "按住可自由拖动位置";
        UpdateClock();
    }

    private static void BuildTacticalClockRule(Canvas canvas, double width, string accentHex)
    {
        var accent = ThemeManager.ParseColor(accentHex, "#00D8FF");
        var brush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(155, accent.R, accent.G, accent.B));
        canvas.Children.Add(new Line { X1 = 16, Y1 = 5, X2 = width - 16, Y2 = 5, Stroke = brush, StrokeThickness = 0.85 });
        canvas.Children.Add(new Line { X1 = 16, Y1 = 2, X2 = 16, Y2 = 8, Stroke = brush, StrokeThickness = 1.2 });
        canvas.Children.Add(new Line { X1 = width - 16, Y1 = 2, X2 = width - 16, Y2 = 8, Stroke = brush, StrokeThickness = 1.2 });
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        var preset = ThemeManager.GetActive(_controller.Config);
        if (preset.ChromeStyle == ThemeChromeStyle.TacticalHud)
        {
            string[] enDays = ["SUN", "MON", "TUE", "WED", "THU", "FRI", "SAT"];
            DateLineText.Text = $"[ {now:MM.dd} // {enDays[(int)now.DayOfWeek]} ]";
        }
        else
        {
            string[] cnDays = ["星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"];
            DateLineText.Text = $"{now:MM月dd日} · {cnDays[(int)now.DayOfWeek]}";
        }
        HourText.Text = now.ToString("HH");
        MinuteText.Text = now.ToString("mm");
        ColonText.Opacity = (now.Second % 2 == 0) ? 0.92 : 0.42;
    }

    public async Task RefreshWeatherAsync()
    {
        _retryTimer.Stop();
        _fetchCts?.Cancel();
        _fetchCts?.Dispose();
        _fetchCts = new CancellationTokenSource();
        var ct = _fetchCts.Token;
        _lastLocationKey = BuildLocationKey();

        try
        {
            var snap = await _weatherService.FetchAsync(_controller.Config, ct);
            if (ct.IsCancellationRequested) return;
            if (snap == null)
            {
                WeatherPrimaryText.Text = "离线 · 悬停可重试";
                WeatherDetailText.Text = "请检查网络，或在设置 → 无边框挂件中选择城市";
                ScheduleQuickRetry();
                return;
            }

            _retryCount = 0;
            // Remember auto-detected country so Settings pre-selects the user's country cleanly
            if (_controller.Config.WeatherUseAutoLocation && !string.IsNullOrWhiteSpace(snap.CountryCode) &&
                !string.Equals(_controller.Config.WeatherCountryCode, snap.CountryCode, StringComparison.OrdinalIgnoreCase))
            {
                _controller.Config.WeatherCountryCode = snap.CountryCode;
            }

            WeatherPrimaryText.Text = $"{snap.ConditionText}  {Math.Round(snap.TemperatureC):0}°C  ·  {snap.City}";
            WeatherDetailText.Text = $"体感 {Math.Round(snap.FeelsLikeC):0}°C  ·  湿度 {snap.HumidityPercent}%  ·  风速 {Math.Round(snap.WindKmh):0} km/h  ·  {snap.SourceName}";
            ApplyWeatherIcon(snap.IconKind);
        }
        catch (OperationCanceledException) { }
        catch
        {
            WeatherPrimaryText.Text = "网络波动 · 即将自动重试";
            ScheduleQuickRetry();
        }
    }

    private void ScheduleQuickRetry()
    {
        if (_retryCount >= 3) return;
        _retryTimer.Interval = TimeSpan.FromSeconds(_retryCount == 0 ? 12 : 45);
        _retryCount++;
        _retryTimer.Start();
    }

    private void ApplyWeatherIcon(WeatherIconKind kind)
    {
        (string geom, string colorHex) = kind switch
        {
            WeatherIconKind.ClearDay => (
                "M 9,3 L 9,1.2 M 9,16.8 L 9,15 M 3,9 L 1.2,9 M 16.8,9 L 15,9 M 4.7,4.7 L 3.4,3.4 M 14.6,14.6 L 13.3,13.3 M 13.3,4.7 L 14.6,3.4 M 3.4,14.6 L 4.7,13.3 M 12.2,9 A 3.2,3.2 0 1 1 5.8,9 A 3.2,3.2 0 1 1 12.2,9 Z",
                "#FDE68A"),
            WeatherIconKind.ClearNight => (
                "M 13.8,11.6 A 5.4,5.4 0 1 1 7.4,3.2 A 4.4,4.4 0 0 0 13.8,11.6 Z",
                "#C4B5FD"),
            WeatherIconKind.PartlyCloudy => (
                "M 6.2,6.2 A 2.6,2.6 0 1 1 10.6,4.8 M 5.2,13.8 L 13.6,13.8 A 2.6,2.6 0 0 0 13.2,8.7 A 3.6,3.6 0 0 0 6.3,8.1 A 2.8,2.8 0 0 0 5.2,13.8 Z",
                "#E2E8F0"),
            WeatherIconKind.Cloudy or WeatherIconKind.Fog => (
                "M 4.8,13.4 L 13.6,13.4 A 2.7,2.7 0 0 0 13.2,8.1 A 3.8,3.8 0 0 0 6.0,7.5 A 2.9,2.9 0 0 0 4.8,13.4 Z",
                "#CBD5E1"),
            WeatherIconKind.Rain or WeatherIconKind.HeavyRain => (
                "M 4.6,11.0 L 13.6,11.0 A 2.5,2.5 0 0 0 13.2,6.1 A 3.5,3.5 0 0 0 6.4,5.6 A 2.7,2.7 0 0 0 4.6,11.0 Z M 6.4,13.2 L 5.4,16.0 M 9.6,13.2 L 8.6,16.0 M 12.8,13.2 L 11.8,16.0",
                "#7DD3FC"),
            WeatherIconKind.Thunderstorm => (
                "M 4.6,10.5 L 13.6,10.5 A 2.5,2.5 0 0 0 13.2,5.6 A 3.5,3.5 0 0 0 6.4,5.1 A 2.7,2.7 0 0 0 4.6,10.5 Z M 9.6,10.8 L 7.6,14.0 L 9.8,14.0 L 8.4,17.0",
                "#FBBF24"),
            WeatherIconKind.Snow => (
                "M 4.6,10.8 L 13.6,10.8 A 2.5,2.5 0 0 0 13.2,6.0 A 3.5,3.5 0 0 0 6.4,5.4 A 2.7,2.7 0 0 0 4.6,10.8 Z M 6.5,14.5 L 6.5,14.6 M 9.5,15.5 L 9.5,15.6 M 12.5,14.5 L 12.5,14.6",
                "#E0F2FE"),
            _ => (
                "M 4.8,13.4 L 13.6,13.4 A 2.7,2.7 0 0 0 13.2,8.1 A 3.8,3.8 0 0 0 6.0,7.5 A 2.9,2.9 0 0 0 4.8,13.4 Z",
                "#E2E8F0")
        };

        WeatherIconPath.Data = Geometry.Parse(geom);
        WeatherIconPath.Stroke = WidgetWindowHelper.ParseBrush(colorHex);
    }

    private void Root_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        AnimateOpacity(BtnRefresh, 0.94, 180);
        AnimateOpacity(WeatherDetailText, 0.96, 200);
    }

    private void Root_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        AnimateOpacity(BtnRefresh, 0, 220);
        AnimateOpacity(WeatherDetailText, 0, 240);
    }

    private static void AnimateOpacity(UIElement el, double to, int ms)
    {
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void BtnRefresh_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        WeatherPrimaryText.Text = "正在刷新天气…";
        _ = RefreshWeatherAsync();
    }

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        WidgetWindowHelper.EnableDragMove(
            this, e, _controller.Config.ClockWeatherPos,
            () => _controller.ConfigService.Save(),
            _controller.Config.LockWidgetPositions);
    }
}
