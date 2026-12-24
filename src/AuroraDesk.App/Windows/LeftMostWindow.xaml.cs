using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Models;
using AuroraDesk.Native;

namespace AuroraDesk.App.Windows;

public partial class LeftMostWindow : Window
{
    private readonly AppController _controller;

    public LeftMostWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        if (!_controller.Config.LeftMostPos.HasCustomPosition)
        {
            _controller.Config.LeftMostPos.Left = SystemParameters.WorkArea.Left + 20;
            _controller.Config.LeftMostPos.Top = SystemParameters.WorkArea.Top + 388;
        }

        WidgetWindowHelper.ConfigureDesktopWidget(this, _controller.Config.LeftMostPos, () => _controller.ConfigService.Save());
        _controller.ConfigChanged += () => Dispatcher.Invoke(RefreshUI);
        _controller.UsageStats.StatsChanged += () => Dispatcher.Invoke(RefreshSlots);
        Loaded += (_, _) => RefreshUI();
    }

    public void RefreshUI()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);
        ThemeManager.ApplyPanelChrome(RootBorder, cfg);
        ThemeManager.StyleHeader(AccentBar, HeaderTitleText, cfg,
            preset.ChromeStyle == ThemeChromeStyle.Glass ? "#34D399" : cfg.AccentColorHex);
        DragGlyph.Foreground = ThemeManager.CreateBrush(preset.TextMutedHex);
        RefreshSlots();
    }

    private void RefreshSlots()
    {
        SlotsGrid.Children.Clear();
        var items = _controller.UsageStats.GetMostUsed(_controller.Config.MostSlots);
        var preset = ThemeManager.GetActive(_controller.Config);
        var cardRadius = new CornerRadius(Math.Max(2, preset.CardCornerRadius - 2));
        var labelBrush = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        var bodyFont = ThemeManager.CreateFont(preset.BodyFont);
        var monoFont = ThemeManager.CreateFont(preset.MonoFont);

        for (int i = 0; i < 8; i++)
        {
            if (i < items.Count)
            {
                var entry = items[i];
                string? pngPath = ShellIconHelper.GetOrCacheIconPng(entry.Path, _controller.IconCacheDir);
                var bmp = ShellIconHelper.LoadCachedPng(pngPath) ?? ShellIconHelper.ExtractIcon(entry.Path, 48);

                var card = new Border
                {
                    Style = (Style)FindResource("GlassCardBtn"),
                    CornerRadius = cardRadius,
                    Margin = new Thickness(2.5),
                    Padding = new Thickness(2, 4, 2, 3),
                    ToolTip = $"{entry.Name} · 累计 {entry.Count} 次" + (entry.IsPinned ? "（已置顶）" : "")
                };

                var cellGrid = new Grid();
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                stack.Children.Add(new System.Windows.Controls.Image
                {
                    Source = bmp,
                    Width = 24,
                    Height = 24,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center
                });
                stack.Children.Add(new TextBlock
                {
                    Text = entry.Name,
                    Foreground = labelBrush,
                    FontSize = 9.2,
                    FontFamily = bodyFont,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
                    Margin = new Thickness(2, 3, 2, 0)
                });
                cellGrid.Children.Add(stack);

                var badgeText = new TextBlock
                {
                    Text = entry.IsPinned ? $"★{entry.Count}" : entry.Count.ToString(),
                    Foreground = entry.IsPinned
                        ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(253, 224, 71))
                        : (preset.ChromeStyle == ThemeChromeStyle.SakuraCream
                            ? ThemeManager.CreateBrush("#C9507A")
                            : preset.ChromeStyle == ThemeChromeStyle.StarlightLilac
                                ? ThemeManager.CreateBrush("#F9A8D4")
                                : preset.IsLightTheme
                                    ? ThemeManager.CreateBrush("#C83E37")
                                    : new SolidColorBrush(System.Windows.Media.Color.FromRgb(110, 231, 183))),
                    FontSize = 8.5,
                    FontWeight = FontWeights.Bold,
                    FontFamily = monoFont
                };
                Typography.SetNumeralAlignment(badgeText, FontNumeralAlignment.Tabular);

                var badge = new Border
                {
                    Background = preset.IsLightTheme
                        ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(210, 248, 243, 235))
                        : new SolidColorBrush(System.Windows.Media.Color.FromArgb(185, 16, 20, 34)),
                    CornerRadius = new CornerRadius(Math.Min(5, preset.BadgeCornerRadius)),
                    Padding = new Thickness(3, 0, 3, 0),
                    HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, -1, 0, 0),
                    Child = badgeText
                };
                cellGrid.Children.Add(badge);

                card.Child = cellGrid;
                card.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    _controller.LaunchTarget(entry.Path);
                };

                var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };
                var miOpen = new MenuItem { Header = "打开" };
                miOpen.Click += (_, _) => _controller.LaunchTarget(entry.Path);
                var miPin = new MenuItem { Header = entry.IsPinned ? "取消置顶" : "置顶此应用" };
                miPin.Click += (_, _) => _controller.UsageStats.TogglePin(entry.Path);
                var miReset = new MenuItem { Header = "清零统计次数" };
                miReset.Click += (_, _) => _controller.UsageStats.ResetItemCount(entry.Path);
                menu.Items.Add(miOpen);
                menu.Items.Add(miPin);
                menu.Items.Add(new Separator());
                menu.Items.Add(miReset);
                card.ContextMenu = menu;

                SlotsGrid.Children.Add(card);
            }
            else
            {
                SlotsGrid.Children.Add(new Border
                {
                    Background = preset.IsLightTheme
                        ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 30, 32, 34))
                        : new SolidColorBrush(System.Windows.Media.Color.FromArgb(26, 20, 22, 34)),
                    BorderBrush = preset.IsLightTheme
                        ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(28, 30, 32, 34))
                        : new SolidColorBrush(System.Windows.Media.Color.FromArgb(22, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = cardRadius,
                    Margin = new Thickness(2.5),
                    ToolTip = "统计累计使用次数"
                });
            }
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        WidgetWindowHelper.EnableDragMove(this, e, _controller.Config.LeftMostPos, () => _controller.ConfigService.Save(), _controller.Config.LockWidgetPositions);
    }
}
