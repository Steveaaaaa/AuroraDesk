using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Services;
using AuroraDesk.Native;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using MessageBox = System.Windows.MessageBox;

namespace AuroraDesk.App.Windows;

public partial class DrawerWindow : Window
{
    private sealed record DrawerEntry(string Path, string DisplayName, bool IsDesktopItem, bool IsPublicDesktopItem);

    private readonly AppController _controller;
    private string _openedFolder = "";
    private string _currentFolder = "";
    private string _currentTitle = "";
    private readonly Stack<(string Folder, string Title, bool IsDesktopFolder)> _navigation = new();
    private bool _isDesktopFolder;
    private Border? _pressedRow;
    private System.Windows.Point _dragStartPoint;
    private bool _isDragging;
    private bool _refreshingList;
    private int _visibilityVersion;
    private bool _closing;
    private int _suppressAutoCloseCount;
    private double _dockOffset;

    public DrawerWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        Deactivated += (_, _) => QueueDeactivateCheck();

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
            DwmBlurHelper.EnableDesktopGlass(this, 18);
        };
        PreviewKeyDown += DrawerWindow_PreviewKeyDown;
        PreviewMouseLeftButtonDown += (_, _) => _pressedRow = null;
        PreviewMouseLeftButtonUp += (_, _) => _pressedRow = null;

        Drop += DrawerWindow_Drop;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };

        _controller.ConfigChanged += () => Dispatcher.Invoke(() =>
        {
            if (!IsVisible) return;
            if (_isDesktopFolder && !_controller.Config.KeepDesktopFilesInPlace) HideDrawer();
            else
            {
                ApplyTheme();
                PopulateList();
            }
        });
        _controller.DesktopItemsChanged += () => Dispatcher.Invoke(() =>
        {
            if (IsVisible && !_closing) PopulateList();
        });
    }

    public void CloseIfShowingFolder(string folderPath)
    {
        if (IsVisible && _currentFolder.StartsWith(folderPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            HideDrawer();
        }
    }

    public void OpenFolder(string folderPath, string title, Window anchorRightHub, bool toggle)
    {
        string openedFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folderPath));
        if (toggle && IsVisible && !_closing && string.Equals(_openedFolder, openedFolder, StringComparison.OrdinalIgnoreCase))
        {
            CloseAnimated();
            return;
        }

        _visibilityVersion++;
        if (!Directory.Exists(folderPath)) Directory.CreateDirectory(folderPath);
        _openedFolder = openedFolder;
        _currentFolder = folderPath;
        _currentTitle = title;
        _navigation.Clear();
        _isDesktopFolder = false;
        TitleText.Text = title;

        var wa = SystemParameters.WorkArea;
        double targetLeft = anchorRightHub.Left - Width - 10;
        if (targetLeft < wa.Left + 10) targetLeft = anchorRightHub.Left + anchorRightHub.Width + 10;
        _dockOffset = targetLeft < anchorRightHub.Left ? 12 : -12;
        Left = targetLeft;
        Top = anchorRightHub.Top;
        Height = anchorRightHub.Height;

        FilterBox.Text = "";
        ApplyTheme();
        PopulateList(scrollToTop: true);

        if (!IsVisible)
        {
            bool animate = SystemParameters.ClientAreaAnimation;
            ResetMotion(animate ? 0 : 1, animate ? _dockOffset : 0);
            Show();
            Activate();
            if (animate) AnimateDrawer(1, 0, 190, EasingMode.EaseOut);
        }
        else
        {
            if (_closing)
            {
                _closing = false;
                RootBorder.IsHitTestVisible = true;
                AnimateDrawer(1, 0, 150, EasingMode.EaseOut);
            }
            Activate();
        }
        ItemList.Focus();
    }

    private void QueueDeactivateCheck()
    {
        if (!IsVisible || _closing || _suppressAutoCloseCount > 0 || _isDragging) return;
        int version = _visibilityVersion;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (version != _visibilityVersion || !IsVisible || _closing || _suppressAutoCloseCount > 0 || _isDragging) return;
            if (IsActive) return;
            if (ForegroundProcessHelper.IsForegroundExternalProcess())
            {
                CloseAnimated();
            }
        }));
    }

    private void ApplyTheme()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);
        ThemeManager.ApplyPanelChrome(RootBorder, cfg, setBackground: false);
        ThemeManager.StyleHeader(AccentBar, TitleText, cfg);

        var textPrimary = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        var textSecondary = ThemeManager.CreateBrush(preset.TextSecondaryHex);
        var textMuted = ThemeManager.CreateBrush(preset.TextMutedHex);
        var accent = ThemeManager.CreateBrush(cfg.AccentColorHex, preset.DefaultAccentHex);
        var btnRadius = new CornerRadius(Math.Max(2, preset.CardCornerRadius - 3));

        BtnUp.CornerRadius = btnRadius;
        BtnDir.CornerRadius = btnRadius;
        BtnClose.CornerRadius = btnRadius;
        BtnUpIcon.Foreground = textSecondary;
        BtnDirIcon.Foreground = textSecondary;
        BtnDirLabel.Foreground = textPrimary;
        FilterBorder.CornerRadius = new CornerRadius(Math.Max(2, preset.CardCornerRadius - 2));
        FilterBorder.Background = preset.IsLightTheme
            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(145, 255, 255, 255))
            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(62, 16, 19, 32));
        FilterBorder.BorderBrush = ThemeManager.CreateBrush(preset.CardBorderTopHex);
        FilterSearchIcon.Foreground = textMuted;
        FilterPlaceholder.Foreground = textMuted;
        FilterBox.Foreground = textPrimary;
        FilterBox.CaretBrush = accent;
        EmptyHint.Foreground = textSecondary;
        FooterHint.Foreground = textSecondary;
    }

    private void ResetMotion(double opacity, double offset)
    {
        RootBorder.BeginAnimation(OpacityProperty, null);
        SlideTransform.BeginAnimation(TranslateTransform.XProperty, null);
        RootBorder.Opacity = opacity;
        SlideTransform.X = offset;
    }

    private void AnimateDrawer(double opacity, double offset, int milliseconds, EasingMode easing, Action? completed = null)
    {
        double fromOpacity = RootBorder.Opacity;
        double fromOffset = SlideTransform.X;
        ResetMotion(opacity, offset);
        var duration = TimeSpan.FromMilliseconds(milliseconds);
        var ease = new CubicEase { EasingMode = easing };
        var fade = new DoubleAnimation(fromOpacity, opacity, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        if (completed != null) fade.Completed += (_, _) => completed();
        RootBorder.BeginAnimation(OpacityProperty, fade);
        SlideTransform.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(fromOffset, offset, duration) { EasingFunction = ease, FillBehavior = FillBehavior.Stop });
    }

    private void CloseAnimated()
    {
        if (!IsVisible || _closing) return;
        if (!SystemParameters.ClientAreaAnimation)
        {
            HideDrawer();
            return;
        }

        _closing = true;
        RootBorder.IsHitTestVisible = false;
        int version = ++_visibilityVersion;
        AnimateDrawer(0, _dockOffset, 135, EasingMode.EaseIn, () =>
        {
            if (version == _visibilityVersion) HideDrawer();
        });
    }

    private void HideDrawer()
    {
        _visibilityVersion++;
        _closing = false;
        Hide();
        ResetMotion(1, 0);
        RootBorder.IsHitTestVisible = true;
    }

    private void PopulateList(bool scrollToTop = false)
    {
        if (string.IsNullOrEmpty(_currentFolder)) return;

        var selection = scrollToTop ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : SelectedEntries().Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool restoreFocus = ItemList.IsKeyboardFocusWithin;
        string filter = FilterBox.Text.Trim();
        var entries = _isDesktopFolder
            ? CategoryEntryHelper.EnumerateVisibleFolderEntries(_currentFolder).ToList()
            : CategoryEntryHelper.GetCombinedCategoryEntries(_currentFolder, _controller.DesktopCategories);

        _refreshingList = true;
        try
        {
            ItemList.Items.Clear();
            foreach (var path in _controller.UsageStats.SortDrawerEntries(entries))
            {
                string displayName = UsageStatsService.CleanDisplayName(path);
                if (!string.IsNullOrEmpty(filter) && PinyinHelper.MatchScore(filter, displayName) == 0) continue;

                bool isPublicDesktop = _controller.DesktopCategories.IsPublicDesktopEntry(path);
                bool isDesktopItem = _isDesktopFolder || _controller.DesktopCategories.IsVirtualEntry(path);
                var entry = new DrawerEntry(path, displayName, isDesktopItem, isPublicDesktop);
                var row = CreateItemRow(entry);
                ItemList.Items.Add(row);
                if (selection.Contains(path)) ItemList.SelectedItems.Add(row);
            }
        }
        finally { _refreshingList = false; }

        EmptyHint.Visibility = ItemList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHint.Text = !string.IsNullOrEmpty(filter) ? "没有匹配的项目" : _controller.Config.KeepDesktopFilesInPlace
            ? "此分类暂无项目 · 可拖入其他项重新归类" : "此文件夹暂无文件，可粘贴或拖入";

        bool canGoUp = !_currentFolder.TrimEnd('\\').Equals(_controller.Config.DesktopHubPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(_currentFolder.TrimEnd('\\'))?.Equals(_controller.Config.DesktopHubPath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) == false;
        BtnUp.Visibility = _navigation.Count > 0 || (!_isDesktopFolder && canGoUp) ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelectionHint();
        if (scrollToTop && ItemList.Items.Count > 0) ItemList.ScrollIntoView(ItemList.Items[0]);
        if (restoreFocus && IsActive) ItemList.Focus();
    }

    private Border CreateItemRow(DrawerEntry entry)
    {
        var (path, displayName, isDesktopItem, isPublicDesktopItem) = entry;
        string? png = ShellIconHelper.GetOrCacheIconPng(path, _controller.IconCacheDir);
        var bmp = ShellIconHelper.LoadCachedPng(png) ?? ShellIconHelper.ExtractIcon(path, 48);

        var preset = ThemeManager.GetActive(_controller.Config);
        var row = new Border
        {
            Tag = entry,
            Style = (Style)FindResource("GlassCardBtn"),
            CornerRadius = new CornerRadius(preset.CardCornerRadius),
            Height = 46,
            Margin = new Thickness(0, 0, 0, 5),
            Padding = new Thickness(10, 0, 10, 0)
        };
        if (isPublicDesktopItem) row.ToolTip = $"公共桌面原件 · {path}";
        else if (isDesktopItem) row.ToolTip = $"桌面原件 · {path}";

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new System.Windows.Controls.Image
        {
            Source = bmp,
            Width = 26,
            Height = 26,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        });

        var title = new TextBlock
        {
            Text = displayName,
            Foreground = ThemeManager.CreateBrush(preset.TextPrimaryHex),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            FontFamily = ThemeManager.CreateFont(preset.BodyFont),
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);

        if (Directory.Exists(path))
        {
            var arrow = new TextBlock
            {
                Text = "\uE76C",
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = new SolidColorBrush(System.Windows.Media.Color.FromArgb(165, 203, 213, 225)),
                FontSize = 10,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(arrow, 2);
            grid.Children.Add(arrow);
        }
        else if (isPublicDesktopItem)
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(36, 56, 189, 248)),
                BorderBrush = new SolidColorBrush(System.Windows.Media.Color.FromArgb(60, 56, 189, 248)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(5, 1, 5, 1),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
                Child = new TextBlock
                {
                    Text = "公共",
                    Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(125, 211, 252)),
                    FontSize = 9.5,
                    FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI")
                }
            };
            Grid.SetColumn(badge, 2);
            grid.Children.Add(badge);
        }

        row.Child = grid;

        row.PreviewMouseLeftButtonDown += (_, e) =>
        {
            _pressedRow = row;
            _dragStartPoint = e.GetPosition(null);
            _isDragging = false;
        };

        row.PreviewMouseMove += (_, e) =>
        {
            if (_pressedRow != row || e.LeftButton != MouseButtonState.Pressed
                || Keyboard.Modifiers != ModifierKeys.None || _isDragging) return;
            var pos = e.GetPosition(null);
            if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                _isDragging = true;
                var preview = new DragPreviewWindow(bmp, displayName);
                void OnFeedback(object? s, System.Windows.GiveFeedbackEventArgs fe)
                {
                    preview.UpdatePositionToCursor();
                }

                row.Opacity = 0.35;
                row.GiveFeedback += OnFeedback;
                preview.Show();
                try
                {
                    var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { path });
                    DragDrop.DoDragDrop(row, data, System.Windows.DragDropEffects.Move);
                }
                finally
                {
                    _pressedRow = null;
                    _isDragging = false;
                    row.GiveFeedback -= OnFeedback;
                    row.Opacity = 1.0;
                    preview.Close();
                }

                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    PopulateList();
                }
            }
        };

        row.ContextMenu = BuildRowContextMenu(entry);
        return row;
    }

    private DrawerEntry[] SelectedEntries() => ItemList.SelectedItems.OfType<Border>()
        .Select(row => (DrawerEntry)row.Tag).ToArray();

    private void ItemList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_refreshingList) UpdateSelectionHint();
    }

    private void UpdateSelectionHint()
    {
        FooterHint.Text = ItemList.SelectedItems.Count > 1 ? $"已选 {ItemList.SelectedItems.Count} 项 · Ctrl+C 复制"
            : _controller.Config.KeepDesktopFilesInPlace ? "双击打开 · 拖拽可调整分类 · Ctrl+C 复制"
            : "双击打开 · 拖拽调整分类 · Ctrl+V 粘贴";
    }

    private void ItemList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None || _isDragging
            || e.OriginalSource is not DependencyObject origin
            || ItemsControl.ContainerFromElement(ItemList, origin) is not ListBoxItem { Content: Border { Tag: DrawerEntry entry } }) return;

        e.Handled = true;
        OpenItem(entry.Path, entry.DisplayName, entry.IsDesktopItem);
    }

    private void DrawerWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_closing) return;
        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None && e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseAnimated();
            return;
        }

        if (FilterBox.IsKeyboardFocusWithin) return;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        Action? action = (modifiers, key) switch
        {
            (ModifierKeys.Control, Key.A) => ItemList.SelectAll,
            (ModifierKeys.Control, Key.C) => () => CopyEntries(SelectedEntries(), isCut: false),
            (ModifierKeys.Control, Key.X) => () => CopyEntries(SelectedEntries(), isCut: true),
            (ModifierKeys.Control, Key.V) => PasteIntoCurrentFolder,
            (ModifierKeys.None, Key.F2) => () => WithSelectedEntry(entry => RenameEntry(entry.Path), requireManaged: true),
            (ModifierKeys.None, Key.Delete) => () => DeleteEntriesToRecycleBin(SelectedEntries()),
            (ModifierKeys.None, Key.Enter) => () => WithSelectedEntry(entry => OpenItem(entry.Path, entry.DisplayName, entry.IsDesktopItem)),
            (ModifierKeys.Alt, Key.Enter) => () => WithSelectedEntry(entry => ShellFileOpsHelper.ShowProperties(entry.Path)),
            (ModifierKeys.Alt, Key.Up) or (ModifierKeys.None, Key.Back) => GoUp,
            _ => null
        };
        if (action == null) return;
        e.Handled = true;
        if (!e.IsRepeat) action();
    }

    private void WithSelectedEntry(Action<DrawerEntry> action, bool requireManaged = false)
    {
        if (ItemList.SelectedItems.Count != 1 || ItemList.SelectedItem is not Border { Tag: DrawerEntry entry }) return;
        if (!requireManaged || !entry.IsDesktopItem) action(entry);
    }

    private void PasteIntoCurrentFolder()
    {
        FooterHint.Text = ClipboardFileOperations.PasteInto(_currentFolder, _controller);
        if (IsActive) ItemList.Focus();
    }

    private void CopyEntries(DrawerEntry[] entries, bool isCut)
    {
        if (entries.Length == 0) return;
        if (isCut && (_controller.Config.KeepDesktopFilesInPlace || entries.Any(entry => entry.IsDesktopItem)))
        {
            FooterHint.Text = "原件受保护，不能直接剪切；可复制或拖拽改分类。";
            return;
        }

        FooterHint.Text = ClipboardFileOperations.TryWrite(entries.Select(entry => entry.Path).ToArray(), isCut)
            ? isCut ? $"已剪切 {entries.Length} 项，按 Ctrl+V 移动" : $"已复制 {entries.Length} 项"
            : "无法写入剪贴板，请重试。";
    }

    private void OpenItem(string path, string displayName, bool isDesktopItem, bool asAdmin = false)
    {
        if (Directory.Exists(path))
        {
            _controller.UsageStats.RecordFolderOpen(path);
            _navigation.Push((_currentFolder, _currentTitle, _isDesktopFolder));
            _isDesktopFolder = isDesktopItem;
            _currentFolder = path;
            _currentTitle = displayName;
            TitleText.Text = displayName;
            FilterBox.Text = "";
        }
        else
        {
            _controller.LaunchTarget(path, asAdmin);
        }

        PopulateList(scrollToTop: true);
    }

    private ContextMenu BuildRowContextMenu(DrawerEntry entry)
    {
        var (path, displayName, isDesktopItem, _) = entry;
        var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };
        menu.Opened += (_, _) => _suppressAutoCloseCount++;
        menu.Closed += (_, _) => _suppressAutoCloseCount = Math.Max(0, _suppressAutoCloseCount - 1);

        var miOpen = new MenuItem { Header = "打开", InputGestureText = "Enter" };
        miOpen.Click += (_, _) => OpenItem(path, displayName, isDesktopItem);
        menu.Items.Add(miOpen);

        if (!Directory.Exists(path))
        {
            var miAdmin = new MenuItem { Header = "以管理员身份运行" };
            miAdmin.Click += (_, _) => OpenItem(path, displayName, isDesktopItem, asAdmin: true);
            menu.Items.Add(miAdmin);
        }

        menu.Items.Add(new Separator());

        DrawerEntry[] MenuSelection()
        {
            var selection = SelectedEntries();
            return selection.Contains(entry) ? selection : [entry];
        }

        var miCopy = new MenuItem { Header = "复制", InputGestureText = "Ctrl+C" };
        miCopy.Click += (_, _) => CopyEntries(MenuSelection(), isCut: false);
        menu.Items.Add(miCopy);

        if (!_controller.Config.KeepDesktopFilesInPlace && !isDesktopItem)
        {
            var miCut = new MenuItem { Header = "剪切", InputGestureText = "Ctrl+X" };
            miCut.Click += (_, _) => CopyEntries(MenuSelection(), isCut: true);
            menu.Items.Add(miCut);

            var miPaste = new MenuItem { Header = "粘贴到当前文件夹", InputGestureText = "Ctrl+V" };
            miPaste.Click += (_, _) => PasteIntoCurrentFolder();
            menu.Items.Add(miPaste);
        }

        var miExplore = new MenuItem { Header = "打开所在位置" };
        miExplore.Click += (_, _) => AppController.OpenInExplorer(path);
        menu.Items.Add(miExplore);

        // Move to another category works for BOTH managed files AND virtual/public desktop shortcuts!
        var miMove = new MenuItem { Header = "移动到其他分类" };
        foreach (var cat in _controller.Config.Categories)
        {
            string destDir = Path.Combine(_controller.Config.DesktopHubPath, cat.FolderName);
            if (string.Equals(destDir.TrimEnd('\\'), _currentFolder.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
            var sub = new MenuItem { Header = cat.Title };
            string targetFolderName = cat.FolderName;
            sub.Click += (_, _) =>
            {
                var targets = MenuSelection();
                int movedCount = 0;
                foreach (var item in targets)
                {
                    if (_controller.MoveItemToCategory(item.Path, targetFolderName, out _)) movedCount++;
                }
                if (movedCount > 0) FooterHint.Text = $"已归类 {movedCount} 项到「{cat.Title}」";
            };
            miMove.Items.Add(sub);
        }
        if (miMove.Items.Count > 0) menu.Items.Add(miMove);

        if (isDesktopItem)
        {
            var miHide = new MenuItem { Header = "从收纳盒隐藏（不删原件）" };
            miHide.Click += (_, _) =>
            {
                foreach (var item in MenuSelection()) _controller.HideDesktopItem(item.Path);
            };
            menu.Items.Add(miHide);

            menu.Items.Add(new Separator());
            var properties = new MenuItem { Header = "属性", InputGestureText = "Alt+Enter" };
            properties.Click += (_, _) => ShellFileOpsHelper.ShowProperties(path);
            menu.Items.Add(properties);
            return menu;
        }

        var miRename = new MenuItem { Header = "重命名", InputGestureText = "F2" };
        miRename.Click += (_, _) => RenameEntry(path);
        menu.Items.Add(miRename);

        menu.Items.Add(new Separator());

        var miProps = new MenuItem { Header = "属性", InputGestureText = "Alt+Enter" };
        miProps.Click += (_, _) => ShellFileOpsHelper.ShowProperties(path);
        menu.Items.Add(miProps);

        var miDelete = new MenuItem
        {
            Header = "删除（移至回收站）",
            InputGestureText = "Delete",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 165, 165))
        };
        miDelete.Click += (_, _) => DeleteEntriesToRecycleBin(MenuSelection());
        menu.Items.Add(miDelete);

        return menu;
    }

    private void RenameEntry(string path)
    {
        bool isDir = Directory.Exists(path);
        string ext = isDir ? "" : Path.GetExtension(path);
        string oldStem = isDir ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);

        _suppressAutoCloseCount++;
        bool? dialogResult;
        string newStem;
        try
        {
            var dlg = new CategoryEditDialog("重命名项目", oldStem, "", "#A78BFA", simpleRenameMode: true)
            {
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            dialogResult = dlg.ShowDialog();
            newStem = dlg.CategoryTitle.Trim();
        }
        finally
        {
            _suppressAutoCloseCount = Math.Max(0, _suppressAutoCloseCount - 1);
        }

        if (dialogResult != true) return;

        foreach (char c in Path.GetInvalidFileNameChars()) newStem = newStem.Replace(c.ToString(), "");
        if (string.IsNullOrEmpty(newStem) || string.Equals(newStem, oldStem, StringComparison.Ordinal)) return;

        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;
        string newPath = Path.Combine(dir, newStem + ext);
        if (File.Exists(newPath) || Directory.Exists(newPath))
        {
            MessageBox.Show(this, "同目录下已存在同名文件！", "无法重命名");
            return;
        }

        try
        {
            if (isDir) Directory.Move(path, newPath);
            else File.Move(path, newPath);
            _controller.UsageStats.UpdateItemPath(path, newPath);
            if (isDir) _controller.UsageStats.UpdateFolderPrefix(path, newPath);
            _controller.NotifyFilesChanged();
            var renamedRow = ItemList.Items.OfType<Border>().FirstOrDefault(row => row.Tag is DrawerEntry entry
                && string.Equals(entry.Path, newPath, StringComparison.OrdinalIgnoreCase));
            if (renamedRow != null)
            {
                ItemList.SelectedItem = renamedRow;
                ItemList.ScrollIntoView(renamedRow);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"重命名失败：{ex.Message}", "错误");
        }
    }

    private void DeleteEntriesToRecycleBin(DrawerEntry[] entries)
    {
        if (entries.Length == 0) return;
        if (entries.Any(entry => entry.IsDesktopItem))
        {
            FooterHint.Text = "桌面原件受保护；右键可选择「从收纳盒隐藏」。";
            return;
        }

        string label = entries.Length == 1 ? $"「{entries[0].DisplayName}」" : $"选中的 {entries.Length} 项";
        _suppressAutoCloseCount++;
        MessageBoxResult res;
        try
        {
            res = MessageBox.Show(this,
                $"确定将{label}移至系统回收站吗？",
                "确认删除",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);
        }
        finally
        {
            _suppressAutoCloseCount = Math.Max(0, _suppressAutoCloseCount - 1);
        }
        if (res != MessageBoxResult.Yes) return;

        bool completed = ShellFileOpsHelper.MoveToRecycleBin(entries.Select(entry => entry.Path).ToArray(), new WindowInteropHelper(this).Handle);
        foreach (var entry in entries)
        {
            if (File.Exists(entry.Path) || Directory.Exists(entry.Path)) continue;
            _controller.UsageStats.RemoveFromRecent(entry.Path);
            _controller.UsageStats.ResetItemCount(entry.Path);
        }
        _controller.NotifyFilesChanged();
        FooterHint.Text = completed ? $"已移至回收站：{entries.Length} 项。" : "操作未完成，请检查文件是否仍在此处。";
        if (IsActive) ItemList.Focus();
    }

    private void DrawerWindow_Drop(object sender, System.Windows.DragEventArgs e)
    {
        if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files || !Directory.Exists(_currentFolder)) return;

        string? targetCategoryFolder = _controller.Config.Categories
            .FirstOrDefault(c => string.Equals(
                Path.TrimEndingDirectorySeparator(Path.Combine(_controller.Config.DesktopHubPath, c.FolderName)),
                Path.TrimEndingDirectorySeparator(_currentFolder),
                StringComparison.OrdinalIgnoreCase))?.FolderName;

        int moved = 0;
        if (!string.IsNullOrEmpty(targetCategoryFolder))
        {
            foreach (var src in files)
            {
                if (_controller.MoveItemToCategory(src, targetCategoryFolder, out _)) moved++;
            }
        }
        else if (!_controller.Config.KeepDesktopFilesInPlace)
        {
            foreach (var src in files)
            {
                try
                {
                    string dst = Path.Combine(_currentFolder, Path.GetFileName(src));
                    if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Directory.Exists(src)) Directory.Move(src, dst);
                    else if (File.Exists(src)) File.Move(src, dst);
                    else continue;
                    _controller.UsageStats.UpdateItemPath(src, dst);
                    moved++;
                }
                catch { }
            }
            if (moved > 0) _controller.NotifyFilesChanged();
        }

        if (moved > 0) FooterHint.Text = $"已放入 {moved} 项";
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterPlaceholder.Visibility = string.IsNullOrEmpty(FilterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
        PopulateList();
    }

    private void BtnUp_Click(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        GoUp();
    }

    private void GoUp()
    {
        if (_navigation.TryPop(out var previous))
        {
            (_currentFolder, _currentTitle, _isDesktopFolder) = previous;
            TitleText.Text = _currentTitle;
            FilterBox.Text = "";
            PopulateList(scrollToTop: true);
            return;
        }
        string? parent = Path.GetDirectoryName(_currentFolder.TrimEnd('\\'));
        if (!string.IsNullOrEmpty(parent) && parent.StartsWith(_controller.Config.DesktopHubPath, StringComparison.OrdinalIgnoreCase)
            && !parent.Equals(_controller.Config.DesktopHubPath, StringComparison.OrdinalIgnoreCase))
        {
            _currentFolder = parent;
            _currentTitle = Path.GetFileName(parent);
            TitleText.Text = _currentTitle;
            PopulateList(scrollToTop: true);
        }
    }

    private void BtnOpenDir_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; AppController.OpenInExplorer(_currentFolder); }
    private void BtnClose_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; CloseAnimated(); }
}
