using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Media.Animation;
using AuroraDesk.App.Helpers;
using AuroraDesk.App.Windows;
using AuroraDesk.Native;
using Microsoft.Win32;

namespace AuroraDesk.App;

public partial class App : System.Windows.Application
{
    private Mutex? _instanceMutex;
    private bool _ownsInstanceMutex;
    private AppController? _controller;
    private LeftSystemWindow? _leftSystem;
    private LeftRecentWindow? _leftRecent;
    private LeftMostWindow? _leftMost;
    private RightHubWindow? _rightHub;
    private ClockWeatherWindow? _clockWeather;
    private AudioVisualizerWindow? _audioVisualizer;
    private TelemetryHudWindow? _telemetryHud;
    private DrawerWindow? _drawer;
    private SearchWindow? _search;
    private SettingsWindow? _settings;
    private NotifyIcon? _trayIcon;
    private GlobalHotkeyHelper? _hotkey;
    private TaskbarTransparencyService? _taskbarService;
    private string _registeredHotkeySpec = "";
    private readonly CancellationTokenSource _appLifetime = new();

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private void GlassCard_Press(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (!SystemParameters.ClientAreaAnimation || sender is not System.Windows.Controls.Border card) return;
        if (card.RenderTransform is not System.Windows.Media.ScaleTransform scale || scale.IsFrozen)
        {
            scale = new System.Windows.Media.ScaleTransform(1, 1);
            card.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
            card.RenderTransform = scale;
        }
        AnimateCardScale(scale, 0.985, 65);
    }

    private void GlassCard_Release(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is System.Windows.Controls.Border { RenderTransform: System.Windows.Media.ScaleTransform scale } && !scale.IsFrozen)
            AnimateCardScale(scale, 1, 115);
    }

    private static void AnimateCardScale(System.Windows.Media.ScaleTransform scale, double target, int milliseconds)
    {
        var animation = new DoubleAnimation(scale.ScaleX, target, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        scale.ScaleX = target;
        scale.ScaleY = target;
        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleXProperty, animation);
        scale.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, animation);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (UpdateInstaller.TryApply(e.Args))
        {
            Shutdown();
            return;
        }

        _instanceMutex = new Mutex(true, "AuroraDesk_SingleInstance_Mutex", out _ownsInstanceMutex);
        if (!_ownsInstanceMutex)
        {
            System.Windows.MessageBox.Show("AuroraDesk 已经在后台运行，请点击右下角托盘图标或按 Alt + Space 打开搜索！", "AuroraDesk");
            Shutdown();
            return;
        }

        _controller = new AppController();
        ThemeManager.ApplyGlobalThemeResources(_controller.Config);
        _controller.ConfigChanged += () => Dispatcher.Invoke(() => ThemeManager.ApplyGlobalThemeResources(_controller.Config));

        if (!_controller.Config.Initialized || _controller.Config.OnboardingVersion < Core.Models.AppConfig.CurrentOnboardingVersion)
        {
            var wizard = new WelcomeWizardWindow(_controller);
            bool? ok = wizard.ShowDialog();
            if (ok != true)
            {
                _controller.Config.Initialized = true;
                _controller.Config.OnboardingVersion = Core.Models.AppConfig.CurrentOnboardingVersion;
                _controller.ConfigService.Save();
            }
        }

        _leftSystem = new LeftSystemWindow(_controller);
        _leftRecent = new LeftRecentWindow(_controller);
        _leftMost = new LeftMostWindow(_controller);
        _rightHub = new RightHubWindow(_controller);
        _clockWeather = new ClockWeatherWindow(_controller);
        _audioVisualizer = new AudioVisualizerWindow(_controller);
        _telemetryHud = new TelemetryHudWindow(_controller);
        _drawer = new DrawerWindow(_controller);
        _ = new StorageOpacityController(_controller, _rightHub.RootBorder, _drawer.RootBorder);
        _search = new SearchWindow(_controller);

        _controller.OpenDrawerRequested += (folder, title, toggle) =>
        {
            if (_drawer != null && _rightHub != null)
            {
                _drawer.OpenFolder(folder, title, _rightHub, toggle);
            }
        };
        _controller.CloseDrawerIfMatchesRequested += folder => _drawer?.CloseIfShowingFolder(folder);
        _controller.OpenSearchRequested += () => _search?.OpenAndFocus();
        _controller.OpenSettingsRequested += OpenSettingsWindow;
        _controller.ThemeLayoutRequested += () => Dispatcher.Invoke(ResetWidgetPositions);

        _leftSystem.Show();
        if (_controller.Config.ShowRecentWidget) _leftRecent.Show();
        if (_controller.Config.ShowMostWidget) _leftMost.Show();
        if (_controller.Config.ShowClockWeatherWidget) _clockWeather.Show();
        if (_controller.Config.ShowAudioVisualizerWidget) _audioVisualizer.Show();
        if (_controller.Config.ShowTelemetryWidget) _telemetryHud.Show();
        _rightHub.Show();

        // Register configurable global search hotkey on RightHub window handle
        _hotkey = new GlobalHotkeyHelper();
        ApplySearchHotkey(showConflictNotice: true);

        DesktopWindowPin.ExplorerRestarted += OnExplorerRestarted;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            DesktopIconsHelper.SetSystemIconsHidden(_controller.Config.HideDesktopIcons);
            DesktopIconsHelper.SetDesktopIconsVisible(!_controller.Config.HideDesktopIcons);
            _controller.ApplyAutostart(_controller.Config.AutoStart);
            _controller.UpdateDesktopWatcher();
            if (_controller.Config.AutoTidyDesktop && !_controller.Config.KeepDesktopFilesInPlace)
            {
                _controller.RunTidyDesktop(showNotice: false);
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
        _taskbarService = new TaskbarTransparencyService(GitHubUpdateService.InstalledTaskbarComponent);
        ApplyTaskbarTransparency();
        _controller.ConfigChanged += ApplyTaskbarTransparency;
        _controller.ConfigChanged += ApplyWidgetVisibility;
        _controller.ConfigChanged += () => Dispatcher.Invoke(() => ApplySearchHotkey(showConflictNotice: true));
        SetupTrayIcon();
        UpdateInstaller.SignalReadyAndCleanUp(e.Args);
        _ = CheckForUpdateAsync();
    }

    private async Task CheckForUpdateAsync()
    {
        if (_controller == null) return;
        GitHubRelease? release;
        try
        {
            release = await GitHubUpdateService.CheckAsync(_controller.Config.IgnoredUpdateVersion, _appLifetime.Token);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or JsonException or
                                     System.IO.IOException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException)
        {
            return;
        }

        if (release == null || _appLifetime.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
        var updateWin = new UpdateWindow(release, _controller.ConfigService);
        if (_settings != null && _settings.IsVisible) updateWin.Owner = _settings;
        updateWin.Loaded += (_, _) => DesktopWindowPin.BringAboveWidgets(updateWin);
        updateWin.ShowDialog();
    }

    private void ApplyWidgetVisibility()
    {
        if (_controller == null) return;
        Dispatcher.Invoke(() =>
        {
            static void SyncVis(Window? w, bool show)
            {
                if (w == null) return;
                if (show) { if (!w.IsVisible) w.Show(); }
                else { if (w.IsVisible) w.Hide(); }
            }

            SyncVis(_leftRecent, _controller.Config.ShowRecentWidget);
            SyncVis(_leftMost, _controller.Config.ShowMostWidget);
            SyncVis(_clockWeather, _controller.Config.ShowClockWeatherWidget);
            SyncVis(_audioVisualizer, _controller.Config.ShowAudioVisualizerWidget);
            SyncVis(_telemetryHud, _controller.Config.ShowTelemetryWidget);
            if (_settings != null && _settings.IsVisible)
            {
                DesktopWindowPin.TuckWidgetsBehind(_settings);
            }
        });
    }

    private void ApplySearchHotkey(bool showConflictNotice)
    {
        if (_controller == null || _hotkey == null || _rightHub == null) return;
        string desired = string.IsNullOrWhiteSpace(_controller.Config.SearchHotkey) ? "Alt+Space" : _controller.Config.SearchHotkey;
        if (string.Equals(desired, _registeredHotkeySpec, StringComparison.OrdinalIgnoreCase) && _hotkey.IsRegistered)
            return;

        bool ok = _hotkey.Register(_rightHub, desired, () => Dispatcher.Invoke(() => _search?.OpenAndFocus()));
        _registeredHotkeySpec = _hotkey.ActiveHotkey;
        _controller.ActiveSearchHotkey = _hotkey.ActiveHotkey;
        _controller.SearchHotkeyRegistered = ok;

        if (_trayIcon != null)
        {
            _trayIcon.Text = ok
                ? $"AuroraDesk ({_hotkey.ActiveHotkey} 搜索)"
                : $"AuroraDesk ({_hotkey.ActiveHotkey} 已被占用)";
        }

        if (!ok && showConflictNotice)
        {
            _controller.PostStatusNotice($"快捷键 {_hotkey.ActiveHotkey} 已被其他软件占用，可在设置中更换");
        }
    }

    private void OnExplorerRestarted()
    {
        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Visible = true;
            }
            ApplyTaskbarTransparency();
            if (_rightHub != null) WidgetWindowHelper.ClampToWorkArea(_rightHub);
            if (_clockWeather != null) WidgetWindowHelper.ClampToWorkArea(_clockWeather);
            if (_audioVisualizer != null) WidgetWindowHelper.ClampToWorkArea(_audioVisualizer);
            if (_telemetryHud != null) WidgetWindowHelper.ClampToWorkArea(_telemetryHud);
        }));
    }

    private void OnPowerModeChanged(object? sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Dispatcher.BeginInvoke(new Action(() =>
        {
            _clockWeather?.ScheduleResumeRefresh();
            _telemetryHud?.NotifySystemResumed();
        }));
    }

    private void ApplyTaskbarTransparency()
    {
        if (_controller == null || _taskbarService == null) return;
        _taskbarService.Configure(
            _controller.Config.EnableTaskbarTransparency,
            _controller.Config.TaskbarMode,
            _controller.Config.TaskbarDarkOnMaximize,
            _controller.Config.TaskbarUseXamlTap,
            _controller.Config.TaskbarAdaptiveSampling);
    }

    private void OpenSettingsWindow()
    {
        if (_controller == null) return;
        if (_settings != null && _settings.IsVisible)
        {
            if (_settings.WindowState == WindowState.Minimized) _settings.WindowState = WindowState.Normal;
            _settings.Activate();
            DesktopWindowPin.BringAboveWidgets(_settings);
            return;
        }
        _settings = new SettingsWindow(_controller, ResetWidgetPositions);
        _settings.Closed += (_, _) => _settings = null;
        _settings.Show();
        _settings.Activate();
        DesktopWindowPin.BringAboveWidgets(_settings);
    }

    private void ResetWidgetPositions()
    {
        if (_controller == null) return;
        var wa = SystemParameters.WorkArea;
        var preset = ThemeManager.GetActive(_controller.Config);
        var layout = ThemeManager.ComputeLayout(preset.LayoutStyle, wa);

        _controller.Config.LeftSystemPos.Left = layout.LeftSystem.X;
        _controller.Config.LeftSystemPos.Top = layout.LeftSystem.Y;
        _controller.Config.LeftSystemPos.HasCustomPosition = false;
        _controller.Config.LeftRecentPos.Left = layout.LeftRecent.X;
        _controller.Config.LeftRecentPos.Top = layout.LeftRecent.Y;
        _controller.Config.LeftRecentPos.HasCustomPosition = false;
        _controller.Config.LeftMostPos.Left = layout.LeftMost.X;
        _controller.Config.LeftMostPos.Top = layout.LeftMost.Y;
        _controller.Config.LeftMostPos.HasCustomPosition = false;
        _controller.Config.RightHubPos.Left = layout.RightHub.X;
        _controller.Config.RightHubPos.Top = layout.RightHub.Y;
        _controller.Config.RightHubPos.HasCustomPosition = false;
        _controller.Config.ClockWeatherPos.Left = layout.ClockWeather.X;
        _controller.Config.ClockWeatherPos.Top = layout.ClockWeather.Y;
        _controller.Config.ClockWeatherPos.HasCustomPosition = false;
        _controller.Config.AudioVisualizerPos.Left = layout.AudioVisualizer.X;
        _controller.Config.AudioVisualizerPos.Top = layout.AudioVisualizer.Y;
        _controller.Config.AudioVisualizerPos.HasCustomPosition = false;
        _controller.Config.TelemetryPos.Left = layout.Telemetry.X;
        _controller.Config.TelemetryPos.Top = layout.Telemetry.Y;
        _controller.Config.TelemetryPos.HasCustomPosition = false;

        if (_leftSystem != null) { _leftSystem.Left = layout.LeftSystem.X; _leftSystem.Top = layout.LeftSystem.Y; WidgetWindowHelper.ClampToWorkArea(_leftSystem); }
        if (_leftRecent != null) { _leftRecent.Left = layout.LeftRecent.X; _leftRecent.Top = layout.LeftRecent.Y; WidgetWindowHelper.ClampToWorkArea(_leftRecent); }
        if (_leftMost != null) { _leftMost.Left = layout.LeftMost.X; _leftMost.Top = layout.LeftMost.Y; WidgetWindowHelper.ClampToWorkArea(_leftMost); }
        if (_rightHub != null) { _rightHub.Left = layout.RightHub.X; _rightHub.Top = layout.RightHub.Y; WidgetWindowHelper.ClampToWorkArea(_rightHub); }
        if (_clockWeather != null) { _clockWeather.Left = layout.ClockWeather.X; _clockWeather.Top = layout.ClockWeather.Y; WidgetWindowHelper.ClampToWorkArea(_clockWeather); }
        if (_audioVisualizer != null) { _audioVisualizer.Left = layout.AudioVisualizer.X; _audioVisualizer.Top = layout.AudioVisualizer.Y; WidgetWindowHelper.ClampToWorkArea(_audioVisualizer); }
        if (_telemetryHud != null) { _telemetryHud.Left = layout.Telemetry.X; _telemetryHud.Top = layout.Telemetry.Y; WidgetWindowHelper.ClampToWorkArea(_telemetryHud); }
        _controller.ConfigService.Save();
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new NotifyIcon
        {
            Icon = CreateAuroraTrayIcon(),
            Text = "AuroraDesk 桌面工作台 (Alt + Space 秒搜)",
            Visible = true
        };

        var menu = new ContextMenuStrip();
        menu.Items.Add("全局秒搜 (Alt + Space)", null, (_, _) => Dispatcher.Invoke(() => _search?.OpenAndFocus()));
        menu.Items.Add("整理桌面新文件", null, (_, _) => Dispatcher.Invoke(() => _controller?.RunTidyDesktop(true)));
        menu.Items.Add("切换任务栏透明", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (_controller == null) return;
            _controller.Config.EnableTaskbarTransparency = !_controller.Config.EnableTaskbarTransparency;
            _controller.NotifyConfigUpdated();
        }));
        menu.Items.Add("切换桌面图标显示/隐藏", null, (_, _) => Dispatcher.Invoke(() =>
        {
            if (_controller == null) return;
            _controller.Config.HideDesktopIcons = !_controller.Config.HideDesktopIcons;
            DesktopIconsHelper.SetSystemIconsHidden(_controller.Config.HideDesktopIcons);
            DesktopIconsHelper.SetDesktopIconsVisible(!_controller.Config.HideDesktopIcons);
            _controller.NotifyConfigUpdated();
        }));
        var lockItem = new ToolStripMenuItem("锁定挂件位置")
        {
            Checked = _controller?.Config.LockWidgetPositions ?? true
        };
        lockItem.Click += (_, _) => Dispatcher.Invoke(() =>
        {
            if (_controller == null) return;
            _controller.Config.LockWidgetPositions = !_controller.Config.LockWidgetPositions;
            lockItem.Checked = _controller.Config.LockWidgetPositions;
            _controller.NotifyConfigUpdated();
            _controller.PostStatusNotice(_controller.Config.LockWidgetPositions
                ? "已锁定挂件位置（按住 Alt + 左键可微调）"
                : "已解锁挂件位置");
        });
        menu.Opening += (_, _) =>
        {
            if (_controller != null) lockItem.Checked = _controller.Config.LockWidgetPositions;
        };
        menu.Items.Add(lockItem);
        menu.Items.Add("打开设置", null, (_, _) => Dispatcher.Invoke(OpenSettingsWindow));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出 AuroraDesk", null, (_, _) => Dispatcher.Invoke(Shutdown));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(OpenSettingsWindow);
    }

    private static Icon CreateAuroraTrayIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = new GraphicsPath();
            path.AddEllipse(2, 2, 28, 28);
            using var brush = new LinearGradientBrush(new PointF(2, 2), new PointF(30, 30),
                Color.FromArgb(255, 167, 139, 250), Color.FromArgb(255, 56, 189, 248));
            g.FillPath(brush, path);
            using var font = new Font("Segoe UI", 14, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("A", font, Brushes.White, new RectangleF(2, 2, 28, 28), sf);
        }
        IntPtr hIcon = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(hIcon).Clone();
        DestroyIcon(hIcon);
        return icon;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _appLifetime.Cancel();
        DesktopWindowPin.ExplorerRestarted -= OnExplorerRestarted;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        try { _audioVisualizer?.Close(); } catch { }
        try { _telemetryHud?.Close(); } catch { }
        try { _clockWeather?.Close(); } catch { }
        DesktopWindowPin.ShutdownHooks();
        _taskbarService?.Dispose();
        _hotkey?.Dispose();
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _controller?.ShutdownCleanup();
        if (_ownsInstanceMutex) _instanceMutex?.ReleaseMutex();
        _instanceMutex?.Dispose();
        base.OnExit(e);
    }
}
