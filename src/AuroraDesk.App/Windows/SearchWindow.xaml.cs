using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Models;
using AuroraDesk.Native;

namespace AuroraDesk.App.Windows;

public partial class SearchWindow : Window
{
    private const int MaxDisplayResults = 25;
    private readonly AppController _controller;
    private List<SearchResultItem> _currentResults = [];
    private CancellationTokenSource? _searchCts;
    private int _searchSequence;
    private int _suppressDeactivateCount;
    private System.Windows.Point _dragStartPoint;
    private Grid? _pressedRow;
    private bool _isDragging;

    public SearchWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

        SourceInitialized += (_, _) =>
        {
            DesktopWindowPin.MakeToolWindowOnly(this);
        };
        Loaded += (_, _) =>
        {
            DwmBlurHelper.EnableDesktopGlass(this, 16);
            ApplyTheme();
        };

        _controller.ConfigChanged += () => Dispatcher.Invoke(ApplyTheme);

        PreviewMouseLeftButtonUp += (_, _) => _pressedRow = null;
        Deactivated += (_, _) =>
        {
            if (_suppressDeactivateCount == 0 && !_isDragging) Hide();
        };
    }

    private void ApplyTheme()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);
        var accent = ThemeManager.ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex);
        var accentBrush = ThemeManager.CreateBrush(cfg.AccentColorHex, preset.DefaultAccentHex);
        var textPrimary = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        var textSecondary = ThemeManager.CreateBrush(preset.TextSecondaryHex);
        var textMuted = ThemeManager.CreateBrush(preset.TextMutedHex);
        var bodyFont = ThemeManager.CreateFont(preset.BodyFont);

        RootBorder.CornerRadius = new CornerRadius(Math.Min(20, preset.WindowCornerRadius));
        RootBorder.Background = ThemeManager.CreatePanelBackground(cfg, preset.IsLightTheme ? 0.94 : 0.90);
        RootBorder.BorderBrush = ThemeManager.CreateWindowBorderBrush(cfg);

        SearchIcon.Foreground = accentBrush;
        QueryBox.Foreground = textPrimary;
        QueryBox.CaretBrush = accentBrush;
        QueryBox.FontFamily = bodyFont;
        PlaceholderText.Foreground = textMuted;
        PlaceholderText.FontFamily = bodyFont;

        EngineBadge.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(preset.IsLightTheme ? (byte)36 : (byte)42, accent.R, accent.G, accent.B));
        EngineBadge.BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(preset.IsLightTheme ? (byte)96 : (byte)90, accent.R, accent.G, accent.B));
        EngineBadge.CornerRadius = new CornerRadius(Math.Min(8, Math.Max(3, preset.BadgeCornerRadius)));
        EngineBadgeText.Foreground = preset.IsLightTheme ? textPrimary : accentBrush;

        EscBadge.Background = preset.IsLightTheme
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 30, 32, 34))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(32, 255, 255, 255));
        EscBadge.CornerRadius = new CornerRadius(Math.Min(8, Math.Max(3, preset.BadgeCornerRadius)));
        EscBadgeText.Foreground = textMuted;

        Divider.Background = ThemeManager.CreateBrush(preset.InnerRuleHex);
        FooterHintText.Foreground = textMuted;
        ResultCountText.Foreground = textSecondary;

        Resources["SearchRowHoverBrush"] = new SolidColorBrush(preset.IsLightTheme
            ? System.Windows.Media.Color.FromArgb(26, accent.R, accent.G, accent.B)
            : System.Windows.Media.Color.FromArgb(52, 42, 47, 74));
        Resources["SearchRowSelectedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(
            preset.IsLightTheme ? (byte)54 : (byte)86, accent.R, accent.G, accent.B));
    }

    public void OpenAndFocus()
    {
        ApplyTheme();
        var wa = SystemParameters.WorkArea;
        Left = wa.Left + (wa.Width - Width) / 2;
        Top = wa.Top + wa.Height * 0.16;

        UpdateEngineBadge();

        CancelPendingSearch();
        QueryBox.Text = "";
        _currentResults = [];
        ResultsList.Items.Clear();
        ResultsList.Visibility = Visibility.Collapsed;
        Divider.Visibility = Visibility.Collapsed;
        FooterBar.Visibility = Visibility.Collapsed;
        Show();
        Activate();
        QueryBox.Focus();
    }

    private void UpdateEngineBadge()
    {
        int indexed = _controller.Search.DiskIndexedCount;
        bool scanning = _controller.Search.IsDiskScanning;
        if (indexed >= 10000)
            EngineBadgeText.Text = scanning ? $"扫描中 {indexed / 10000.0:0.0}万…" : $"全盘 {indexed / 10000.0:0.0}万项";
        else if (indexed > 0)
            EngineBadgeText.Text = scanning ? $"扫描中 {indexed}…" : $"全盘 {indexed} 项";
        else
            EngineBadgeText.Text = scanning ? "正在建索引…" : "全盘索引";
    }

    private void EngineBadge_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _controller.Search.TriggerDiskRebuild();
        EngineBadgeText.Text = "正在重建全盘索引…";
        FooterHintText.Text = "已触发后台全盘索引刷新，可继续照常搜索。";
    }

    private void CancelPendingSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
    }

    private void QueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        PlaceholderText.Visibility = string.IsNullOrEmpty(QueryBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        string q = QueryBox.Text.Trim();
        CancelPendingSearch();
        int seq = ++_searchSequence;

        if (string.IsNullOrEmpty(q))
        {
            _currentResults = [];
            ResultsList.Items.Clear();
            ResultsList.Visibility = Visibility.Collapsed;
            Divider.Visibility = Visibility.Collapsed;
            FooterBar.Visibility = Visibility.Collapsed;
            return;
        }

        // 1. Instant 0ms local results (apps, DesktopHub, calculator, system commands)
        var instant = _controller.Search.Query(q, 10);
        RenderResults(instant, searchingMore: true);

        // 2. Standalone full-disk query (fast 45ms debounce so continuous typing stays silky)
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = RunFullDiskSearchAsync(q, seq, cts.Token);
    }

    private async Task RunFullDiskSearchAsync(string query, int seq, CancellationToken ct)
    {
        try
        {
            await Task.Delay(45, ct);
            var combined = await _controller.Search.QueryWithSystemFilesAsync(query, MaxDisplayResults, ct);
            if (ct.IsCancellationRequested || seq != _searchSequence) return;
            await Dispatcher.InvokeAsync(() =>
            {
                if (ct.IsCancellationRequested || seq != _searchSequence || !IsVisible) return;
                UpdateEngineBadge();
                RenderResults(combined, searchingMore: false);
            });
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    private void RenderResults(List<SearchResultItem> items, bool searchingMore)
    {
        string? prevSelectedPath = ResultsList.SelectedIndex >= 0 && ResultsList.SelectedIndex < _currentResults.Count
            ? _currentResults[ResultsList.SelectedIndex].TargetPath
            : null;

        _currentResults = items;
        ResultsList.Items.Clear();

        if (_currentResults.Count == 0)
        {
            ResultsList.Visibility = Visibility.Collapsed;
            Divider.Visibility = searchingMore ? Visibility.Visible : Visibility.Collapsed;
            FooterBar.Visibility = searchingMore ? Visibility.Visible : Visibility.Collapsed;
            ResultCountText.Text = searchingMore ? "正在检索全盘…" : "无匹配项";
            return;
        }

        int restoreIdx = 0;
        for (int i = 0; i < _currentResults.Count; i++)
        {
            var item = _currentResults[i];
            if (prevSelectedPath != null && string.Equals(item.TargetPath, prevSelectedPath, StringComparison.OrdinalIgnoreCase))
                restoreIdx = i;
            ResultsList.Items.Add(CreateResultRow(item));
        }

        Divider.Visibility = Visibility.Visible;
        ResultsList.Visibility = Visibility.Visible;
        FooterBar.Visibility = Visibility.Visible;
        ResultsList.SelectedIndex = restoreIdx;
        FooterHintText.Text = "Enter 打开 · Ctrl+Enter 定位 · 拖拽文件直出 · 语法: ext: folder: !排除 |";
        ResultCountText.Text = searchingMore ? $"{_currentResults.Count} 项 · 检索全盘…" : $"{_currentResults.Count} 项";
    }

    private Grid CreateResultRow(SearchResultItem item)
    {
        var preset = ThemeManager.GetActive(_controller.Config);
        var textPrimary = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        var textSecondary = ThemeManager.CreateBrush(preset.TextSecondaryHex);
        var textMuted = ThemeManager.CreateBrush(preset.TextMutedHex);
        var bodyFont = ThemeManager.CreateFont(preset.BodyFont);
        var accentBrush = ThemeManager.CreateBrush(_controller.Config.AccentColorHex, preset.DefaultAccentHex);

        var grid = new Grid { Background = System.Windows.Media.Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        BitmapSource? iconBmp = null;
        if (item.Kind == "Calc")
        {
            grid.Children.Add(new TextBlock
            {
                Text = "\uE8EF",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = accentBrush,
                FontSize = 16,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Center
            });
        }
        else
        {
            string? png = ShellIconHelper.GetOrCacheIconPng(item.TargetPath, _controller.IconCacheDir);
            iconBmp = ShellIconHelper.LoadCachedPng(png) ?? ShellIconHelper.ExtractIcon(item.TargetPath, 48);
            grid.Children.Add(new System.Windows.Controls.Image
            {
                Source = iconBmp,
                Width = 26,
                Height = 26,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left
            });
        }

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = item.Title,
            Foreground = textPrimary,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            FontFamily = bodyFont,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(new TextBlock
        {
            Text = item.Subtitle,
            Foreground = textSecondary,
            FontSize = 10.5,
            FontFamily = bodyFont,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 1, 0, 0)
        });
        Grid.SetColumn(stack, 1);
        grid.Children.Add(stack);

        // Lazy file size & modified date column for real files/folders
        if (item.Kind is "File" or "Folder" or "HubItem")
        {
            string metaText = ReadQuickMeta(item.TargetPath, item.Kind == "Folder");
            if (!string.IsNullOrEmpty(metaText))
            {
                var metaBlock = new TextBlock
                {
                    Text = metaText,
                    Foreground = textMuted,
                    FontSize = 10.5,
                    FontFamily = ThemeManager.CreateFont(preset.MonoFont),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(10, 0, 4, 0)
                };
                Typography.SetNumeralAlignment(metaBlock, FontNumeralAlignment.Tabular);
                Grid.SetColumn(metaBlock, 2);
                grid.Children.Add(metaBlock);
            }
        }

        var (tagLabel, tagFg) = item.Kind switch
        {
            "Calc" => ("计算", preset.IsLightTheme ? System.Windows.Media.Color.FromRgb(124, 58, 237) : System.Windows.Media.Color.FromRgb(196, 181, 253)),
            "HubItem" => ("收纳", preset.IsLightTheme ? System.Windows.Media.Color.FromRgb(2, 132, 199) : System.Windows.Media.Color.FromRgb(125, 211, 252)),
            "App" => ("应用", preset.IsLightTheme ? System.Windows.Media.Color.FromRgb(5, 150, 105) : System.Windows.Media.Color.FromRgb(167, 243, 208)),
            "Folder" => ("文件夹", preset.IsLightTheme ? System.Windows.Media.Color.FromRgb(180, 83, 9) : System.Windows.Media.Color.FromRgb(253, 230, 138)),
            "File" => ("文件", preset.IsLightTheme ? System.Windows.Media.Color.FromRgb(71, 85, 105) : System.Windows.Media.Color.FromRgb(203, 213, 225)),
            _ => ("系统", preset.IsLightTheme ? System.Windows.Media.Color.FromRgb(147, 51, 234) : System.Windows.Media.Color.FromRgb(216, 180, 254))
        };

        var tagPill = new Border
        {
            Background = preset.IsLightTheme
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 30, 32, 34))
                : new SolidColorBrush(System.Windows.Media.Color.FromArgb(26, 255, 255, 255)),
            CornerRadius = new CornerRadius(Math.Min(6, Math.Max(2, preset.BadgeCornerRadius))),
            Padding = new Thickness(6, 2, 6, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
            Child = new TextBlock
            {
                Text = tagLabel,
                Foreground = new SolidColorBrush(tagFg),
                FontSize = 10,
                FontFamily = bodyFont
            }
        };
        Grid.SetColumn(tagPill, 3);
        grid.Children.Add(tagPill);

        bool isFsItem = item.Kind is "File" or "Folder" or "HubItem" or "App" &&
                        (File.Exists(item.TargetPath) || Directory.Exists(item.TargetPath));
        if (isFsItem)
        {
            grid.ContextMenu = BuildItemContextMenu(item);
            AttachDragOutSupport(grid, item, iconBmp);
        }

        return grid;
    }

    private void AttachDragOutSupport(Grid row, SearchResultItem item, BitmapSource? iconBmp)
    {
        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressedRow = row;
            _dragStartPoint = e.GetPosition(null);
            _isDragging = false;
        };

        row.PreviewMouseMove += (_, e) =>
        {
            if (_pressedRow != row || e.LeftButton != MouseButtonState.Pressed || _isDragging) return;
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                _isDragging = true;
                var preview = new DragPreviewWindow(iconBmp, item.Title);
                void OnFeedback(object? s, System.Windows.GiveFeedbackEventArgs fe) => preview.UpdatePositionToCursor();
                row.GiveFeedback += OnFeedback;
                preview.Show();
                try
                {
                    var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { item.TargetPath });
                    DragDrop.DoDragDrop(row, data, System.Windows.DragDropEffects.Copy | System.Windows.DragDropEffects.Move);
                }
                finally
                {
                    _pressedRow = null;
                    _isDragging = false;
                    row.GiveFeedback -= OnFeedback;
                    preview.Close();
                }
            }
        };
    }

    private static string ReadQuickMeta(string path, bool isFolder)
    {
        try
        {
            if (isFolder)
            {
                var di = new DirectoryInfo(path);
                return di.Exists ? di.LastWriteTime.ToString("yy/MM/dd") : "";
            }
            var fi = new FileInfo(path);
            if (!fi.Exists) return "";
            return $"{FormatBytes(fi.Length)} · {fi.LastWriteTime:yy/MM/dd}";
        }
        catch
        {
            return "";
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return $"{kb:0.#} KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return $"{mb:0.#} MB";
        return $"{mb / 1024.0:0.##} GB";
    }

    private ContextMenu BuildItemContextMenu(SearchResultItem item)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };
        menu.Opened += (_, _) => _suppressDeactivateCount++;
        menu.Closed += (_, _) => _suppressDeactivateCount = Math.Max(0, _suppressDeactivateCount - 1);

        var miOpen = new MenuItem { Header = "打开", InputGestureText = "Enter" };
        miOpen.Click += (_, _) => { Hide(); _controller.LaunchTarget(item.TargetPath); };
        menu.Items.Add(miOpen);

        var miLocate = new MenuItem { Header = "打开所在位置", InputGestureText = "Ctrl+Enter" };
        miLocate.Click += (_, _) => { Hide(); AppController.OpenInExplorer(item.TargetPath); };
        menu.Items.Add(miLocate);

        if (!Directory.Exists(item.TargetPath))
        {
            var miAdmin = new MenuItem { Header = "以管理员身份运行" };
            miAdmin.Click += (_, _) => { Hide(); _controller.LaunchTarget(item.TargetPath, asAdmin: true); };
            menu.Items.Add(miAdmin);
        }

        menu.Items.Add(new Separator());

        var miCopyFile = new MenuItem { Header = "复制文件", InputGestureText = "Ctrl+C" };
        miCopyFile.Click += (_, _) => CopyItemFile(item);
        menu.Items.Add(miCopyFile);

        var miCopyPath = new MenuItem { Header = "复制完整路径", InputGestureText = "Ctrl+Shift+C" };
        miCopyPath.Click += (_, _) => CopyPathToClipboard(item.TargetPath);
        menu.Items.Add(miCopyPath);

        menu.Items.Add(new Separator());

        var miProps = new MenuItem { Header = "属性", InputGestureText = "Alt+Enter" };
        miProps.Click += (_, _) => { Hide(); ShellFileOpsHelper.ShowProperties(item.TargetPath); };
        menu.Items.Add(miProps);

        var miDelete = new MenuItem
        {
            Header = "移至回收站",
            InputGestureText = "Delete",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 165, 165))
        };
        miDelete.Click += (_, _) => DeleteItemToRecycleBin(item);
        menu.Items.Add(miDelete);

        return menu;
    }

    private void CopyItemFile(SearchResultItem item)
    {
        if (File.Exists(item.TargetPath) || Directory.Exists(item.TargetPath))
        {
            bool ok = ClipboardFileOperations.TryWrite([item.TargetPath], isCut: false);
            FooterHintText.Text = ok ? $"已复制文件：{item.Title}" : "无法写入剪贴板。";
        }
    }

    private void CopyPathToClipboard(string path)
    {
        try
        {
            System.Windows.Clipboard.SetText(path);
            FooterHintText.Text = $"已复制路径：{path}";
        }
        catch { }
    }

    private void DeleteItemToRecycleBin(SearchResultItem item)
    {
        if (!File.Exists(item.TargetPath) && !Directory.Exists(item.TargetPath)) return;
        _suppressDeactivateCount++;
        MessageBoxResult res;
        try
        {
            res = System.Windows.MessageBox.Show(this,
                $"确定将「{item.Title}」移至系统回收站吗？\n{item.TargetPath}",
                "确认删除",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
        }
        finally
        {
            _suppressDeactivateCount = Math.Max(0, _suppressDeactivateCount - 1);
        }
        if (res != MessageBoxResult.Yes) return;

        if (ShellFileOpsHelper.MoveToRecycleBin([item.TargetPath], new WindowInteropHelper(this).Handle))
        {
            FooterHintText.Text = $"已移至回收站：{item.Title}";
            QueryBox_TextChanged(QueryBox, null!);
        }
    }

    private SearchResultItem? GetSelectedItem()
    {
        int idx = ResultsList.SelectedIndex;
        return idx >= 0 && idx < _currentResults.Count ? _currentResults[idx] : null;
    }

    private void LaunchSelected(bool locateInExplorer = false)
    {
        var chosen = GetSelectedItem();
        if (chosen == null) return;
        Hide();
        if (locateInExplorer && (File.Exists(chosen.TargetPath) || Directory.Exists(chosen.TargetPath)))
            AppController.OpenInExplorer(chosen.TargetPath);
        else
            _controller.LaunchTarget(chosen.TargetPath);
    }

    private void QueryBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape) { Hide(); e.Handled = true; }
        else if (key == Key.Enter && mods == ModifierKeys.Alt)
        {
            var chosen = GetSelectedItem();
            if (chosen != null) { Hide(); ShellFileOpsHelper.ShowProperties(chosen.TargetPath); e.Handled = true; }
        }
        else if (key == Key.Enter)
        {
            LaunchSelected(locateInExplorer: mods.HasFlag(ModifierKeys.Control));
            e.Handled = true;
        }
        else if (key == Key.C && mods == (ModifierKeys.Control | ModifierKeys.Shift))
        {
            var chosen = GetSelectedItem();
            if (chosen != null) { CopyPathToClipboard(chosen.TargetPath); e.Handled = true; }
        }
        else if (key == Key.Down && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Min(ResultsList.Items.Count - 1, ResultsList.SelectedIndex + 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
        else if (key == Key.Up && ResultsList.Items.Count > 0)
        {
            ResultsList.SelectedIndex = Math.Max(0, ResultsList.SelectedIndex - 1);
            ResultsList.ScrollIntoView(ResultsList.SelectedItem);
            e.Handled = true;
        }
    }

    private void ResultsList_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        var chosen = GetSelectedItem();

        if (key == Key.Enter && mods == ModifierKeys.Alt && chosen != null)
        {
            Hide(); ShellFileOpsHelper.ShowProperties(chosen.TargetPath); e.Handled = true;
        }
        else if (key == Key.Enter)
        {
            LaunchSelected(locateInExplorer: mods.HasFlag(ModifierKeys.Control));
            e.Handled = true;
        }
        else if (key == Key.C && mods == (ModifierKeys.Control | ModifierKeys.Shift) && chosen != null)
        {
            CopyPathToClipboard(chosen.TargetPath);
            e.Handled = true;
        }
        else if (key == Key.C && mods == ModifierKeys.Control && chosen != null)
        {
            CopyItemFile(chosen);
            e.Handled = true;
        }
        else if (key == Key.Delete && chosen != null)
        {
            DeleteItemToRecycleBin(chosen);
            e.Handled = true;
        }
        else if (key == Key.Escape) { Hide(); e.Handled = true; }
    }

    private void ResultsList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => LaunchSelected();
}
