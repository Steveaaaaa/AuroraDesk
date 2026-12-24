using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Models;

namespace AuroraDesk.App.Windows;

public partial class RightHubWindow : Window
{
    private readonly AppController _controller;
    private readonly DispatcherTimer _dateTimer;
    private readonly DispatcherTimer _noticeTimer;

    public RightHubWindow(AppController controller)
    {
        _controller = controller;
        InitializeComponent();

        AdaptHeightToWorkArea();

        if (!_controller.Config.RightHubPos.HasCustomPosition)
        {
            _controller.Config.RightHubPos.Left = Math.Max(300, SystemParameters.WorkArea.Right - Width - 20);
            _controller.Config.RightHubPos.Top = SystemParameters.WorkArea.Top + 32;
        }

        WidgetWindowHelper.ConfigureDesktopWidget(this, _controller.Config.RightHubPos, () => _controller.ConfigService.Save());
        _controller.ConfigChanged += () => Dispatcher.Invoke(RefreshUI);
        _controller.DesktopItemsChanged += () => Dispatcher.Invoke(BuildCategoryCards);
        _controller.UsageStats.StatsChanged += () => Dispatcher.Invoke(BuildCategoryCards);
        _controller.StatusNotice += msg => Dispatcher.Invoke(() => ShowTransientNotice(msg));

        _dateTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _dateTimer.Tick += (_, _) => UpdateDateHeader();

        _noticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _noticeTimer.Tick += (_, _) =>
        {
            _noticeTimer.Stop();
            SysStatusText.Text = "";
            SysStatusText.Visibility = Visibility.Collapsed;
        };

        Loaded += (_, _) =>
        {
            AdaptHeightToWorkArea();
            RefreshUI();
            UpdateDateHeader();
            _dateTimer.Start();
        };
    }

    private void AdaptHeightToWorkArea()
    {
        double waHeight = SystemParameters.WorkArea.Height;
        if (waHeight > 0)
        {
            Height = Math.Clamp(waHeight - 64, 460, 686);
        }
    }

    private void ShowTransientNotice(string message)
    {
        SysStatusText.Text = message;
        SysStatusText.Visibility = Visibility.Visible;
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    public void RefreshUI()
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);

        ThemeManager.ApplyPanelChrome(RootBorder, cfg, setBackground: false);
        ThemeManager.StyleHeader(AccentBar, HeaderTitleText, cfg);

        var accentBrush = ThemeManager.CreateBrush(cfg.AccentColorHex, preset.DefaultAccentHex);
        var textPrimary = ThemeManager.CreateBrush(preset.TextPrimaryHex);
        var textSecondary = ThemeManager.CreateBrush(preset.TextSecondaryHex);
        var dividerBrush = ThemeManager.CreateBrush(preset.InnerRuleHex);
        var bodyFont = ThemeManager.CreateFont(preset.BodyFont);
        var btnRadius = new CornerRadius(Math.Max(2, preset.CardCornerRadius - 2));

        DateText.Foreground = textSecondary;
        DateText.FontFamily = ThemeManager.CreateFont(preset.MonoFont);
        HeaderDivider.Background = dividerBrush;
        FooterDivider.Background = dividerBrush;
        SysStatusText.Foreground = accentBrush;

        foreach (var btn in new[] { BtnTidy, BtnSearch, BtnSettings })
            btn.CornerRadius = btnRadius;
        foreach (var ic in new[] { TidyIcon, SearchIcon, SettingsIcon })
            ic.Foreground = accentBrush;
        foreach (var lb in new[] { TidyLabel, SearchLabel, SettingsLabel })
        {
            lb.Foreground = textPrimary;
            lb.FontFamily = bodyFont;
        }

        BuildCategoryCards();
    }

    private void BuildCategoryCards()
    {
        CategoriesPanel.Children.Clear();
        foreach (var cat in _controller.Config.Categories)
        {
            CategoriesPanel.Children.Add(CreateCategoryCard(cat));
        }
    }

    private Border CreateCategoryCard(CategoryDef cat)
    {
        var cfg = _controller.Config;
        var preset = ThemeManager.GetActive(cfg);
        string folderPath = Path.Combine(cfg.DesktopHubPath, cat.FolderName);
        var entries = CategoryEntryHelper.GetCombinedCategoryEntries(folderPath, _controller.DesktopCategories);
        int itemCount = entries.Count;
        string subtitleText = CategoryEntryHelper.ResolveCardSubtitle(cat, entries, _controller.UsageStats);
        var accentBrush = preset.ChromeStyle == ThemeChromeStyle.SakuraCream
            ? ThemeManager.CreateBrush(cfg.AccentColorHex, preset.DefaultAccentHex)
            : WidgetWindowHelper.ParseBrush(cat.AccentHex);

        var card = new Border
        {
            Style = (Style)FindResource("GlassCardBtn"),
            CornerRadius = new CornerRadius(preset.CardCornerRadius),
            Height = 58,
            Margin = new Thickness(0, 0, 0, 7),
            Padding = new Thickness(11, 8, 10, 8),
            AllowDrop = true,
            ToolTip = $"点击展开「{cat.Title}」（共 {itemCount} 项）· 支持拖入归类"
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var dot = new Border
        {
            Background = accentBrush,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
        switch (preset.ChromeStyle)
        {
            case ThemeChromeStyle.SakuraCream:
                dot.Width = 6.5;
                dot.Height = 6.5;
                dot.CornerRadius = new CornerRadius(3.25);
                dot.BorderBrush = ThemeManager.CreateBrush("#88F5B8B0");
                dot.BorderThickness = new Thickness(1);
                break;
            case ThemeChromeStyle.StarlightLilac:
                dot.Width = 6;
                dot.Height = 6;
                dot.CornerRadius = new CornerRadius(3);
                break;
            case ThemeChromeStyle.InkPaper:
                dot.Width = 5;
                dot.Height = 5;
                dot.CornerRadius = new CornerRadius(1);
                break;
            case ThemeChromeStyle.TacticalHud:
                dot.Width = 2.5;
                dot.Height = 20;
                dot.CornerRadius = new CornerRadius(0);
                break;
            default:
                dot.Width = 6;
                dot.Height = 6;
                dot.CornerRadius = new CornerRadius(3);
                break;
        }
        Grid.SetColumn(dot, 0);

        var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var titleBlock = new TextBlock
        {
            Text = cat.Title,
            Foreground = ThemeManager.CreateBrush(preset.TextPrimaryHex),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            FontFamily = ThemeManager.CreateFont(preset.TitleFont),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Effect = (Effect)FindResource("TextLegibilityShadow")
        };
        textStack.Children.Add(titleBlock);
        textStack.Children.Add(new TextBlock
        {
            Text = subtitleText,
            Foreground = ThemeManager.CreateBrush(preset.TextSecondaryHex),
            FontSize = 10.5,
            FontFamily = ThemeManager.CreateFont(preset.BodyFont),
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 2.5, 0, 0)
        });
        Grid.SetColumn(textStack, 1);

        var countText = new TextBlock
        {
            Text = preset.ChromeStyle == ThemeChromeStyle.TacticalHud ? $"[{itemCount:00}]" : itemCount.ToString(),
            Foreground = preset.ChromeStyle == ThemeChromeStyle.SakuraCream
                ? ThemeManager.CreateBrush("#9E4B68")
                : ThemeManager.CreateBrush(preset.TextPrimaryHex),
            FontSize = preset.ChromeStyle == ThemeChromeStyle.TacticalHud ? 10.5 : 11,
            FontWeight = FontWeights.SemiBold,
            FontFamily = ThemeManager.CreateFont(preset.MonoFont),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(countText, FontNumeralAlignment.Tabular);

        var countPill = new Border
        {
            Background = preset.ChromeStyle == ThemeChromeStyle.SakuraCream
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(44, 232, 121, 155))
                : preset.IsLightTheme
                    ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(40, 30, 32, 34))
                    : preset.ChromeStyle == ThemeChromeStyle.StarlightLilac
                        ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(48, 240, 171, 252))
                        : new SolidColorBrush(System.Windows.Media.Color.FromArgb(46, 255, 255, 255)),
            BorderBrush = preset.ChromeStyle == ThemeChromeStyle.SakuraCream
                ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(72, 232, 121, 155))
                : preset.IsLightTheme
                    ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(48, 40, 36, 32))
                    : preset.ChromeStyle == ThemeChromeStyle.StarlightLilac
                        ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(72, 249, 168, 212))
                        : preset.ChromeStyle == ThemeChromeStyle.TacticalHud
                            ? new SolidColorBrush(System.Windows.Media.Color.FromArgb(110, 0, 216, 255))
                            : new SolidColorBrush(System.Windows.Media.Color.FromArgb(36, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(preset.BadgeCornerRadius),
            MinWidth = 26,
            Height = 20,
            Padding = new Thickness(7, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Child = countText
        };
        Grid.SetColumn(countPill, 2);

        grid.Children.Add(dot);
        grid.Children.Add(textStack);
        grid.Children.Add(countPill);
        card.Child = grid;

        card.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _controller.RequestDrawer(folderPath, cat.Title, toggle: true);
        };

        // Drag & Drop directly onto category card (supports both physical files and virtual desktop items)
        card.DragEnter += (_, e) =>
        {
            if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
            {
                card.BorderBrush = accentBrush;
                card.BorderThickness = new Thickness(1.5);
                card.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(128, 38, 42, 70));
            }
        };
        card.DragLeave += (_, _) =>
        {
            card.ClearValue(Border.BorderBrushProperty);
            card.ClearValue(Border.BorderThicknessProperty);
            card.ClearValue(Border.BackgroundProperty);
        };
        card.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)
                ? System.Windows.DragDropEffects.Move : System.Windows.DragDropEffects.None;
            e.Handled = true;
        };
        card.Drop += (_, e) =>
        {
            card.ClearValue(Border.BorderBrushProperty);
            card.ClearValue(Border.BorderThicknessProperty);
            card.ClearValue(Border.BackgroundProperty);
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is string[] files)
            {
                MoveFilesToCategory(files, cat.FolderName, cat.Title);
            }
        };

        card.ContextMenu = BuildCategoryContextMenu(cat, folderPath);

        return card;
    }

    private ContextMenu BuildCategoryContextMenu(CategoryDef cat, string folderPath)
    {
        var menu = new ContextMenu { Style = (Style)FindResource("DarkContextMenu") };
        var list = _controller.Config.Categories;
        int idx = list.IndexOf(cat);

        var miOpen = new MenuItem { Header = "在资源管理器中打开" };
        miOpen.Click += (_, _) => AppController.OpenInExplorer(folderPath);
        menu.Items.Add(miOpen);

        var miPaste = new MenuItem { Header = "粘贴文件到此收纳盒 (剪贴板无文件)", IsEnabled = false };
        miPaste.Click += (_, _) => PasteClipboardFilesToCategory(folderPath);
        if (!_controller.Config.KeepDesktopFilesInPlace) menu.Items.Add(miPaste);

        menu.Opened += (_, _) =>
        {
            if (_controller.Config.KeepDesktopFilesInPlace) return;
            string[] files;
            bool isCut;
            try { (files, isCut) = ClipboardFileOperations.Read(); }
            catch (ExternalException) { (files, isCut) = ([], false); }
            if (files.Length > 0)
            {
                miPaste.Header = isCut
                    ? $"移动剪贴板文件到此收纳盒 ({files.Length} 项)"
                    : $"粘贴剪贴板文件到此收纳盒 ({files.Length} 项)";
                miPaste.IsEnabled = true;
            }
            else
            {
                miPaste.Header = "粘贴文件到此收纳盒 (剪贴板无文件)";
                miPaste.IsEnabled = false;
            }
        };

        var miRename = new MenuItem { Header = "重命名 / 修改说明与色标" };
        miRename.Click += (_, _) => RenameCategory(cat, folderPath);
        menu.Items.Add(miRename);

        menu.Items.Add(new Separator());

        var miMoveUp = new MenuItem { Header = "上移一位", IsEnabled = idx > 0 };
        miMoveUp.Click += (_, _) =>
        {
            if (idx > 0)
            {
                list.RemoveAt(idx);
                list.Insert(idx - 1, cat);
                _controller.NotifyConfigUpdated();
            }
        };
        menu.Items.Add(miMoveUp);

        var miMoveDown = new MenuItem { Header = "下移一位", IsEnabled = idx >= 0 && idx < list.Count - 1 };
        miMoveDown.Click += (_, _) =>
        {
            if (idx >= 0 && idx < list.Count - 1)
            {
                list.RemoveAt(idx);
                list.Insert(idx + 1, cat);
                _controller.NotifyConfigUpdated();
            }
        };
        menu.Items.Add(miMoveDown);

        var miNew = new MenuItem { Header = "新建收纳盒" };
        miNew.Click += (_, _) => CreateNewCategory();
        menu.Items.Add(miNew);

        menu.Items.Add(new Separator());

        var miDelete = new MenuItem
        {
            Header = "删除收纳盒（图标释放回桌面）",
            Foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(252, 165, 165))
        };
        miDelete.Click += (_, _) => DeleteCategoryAndReleaseToDesktop(cat, folderPath);
        if (!_controller.Config.KeepDesktopFilesInPlace) menu.Items.Add(miDelete);

        return menu;
    }

    private void RenameCategory(CategoryDef cat, string oldFolderPath)
    {
        string initialSubtitle = CategoryEntryHelper.IsAutoGeneratedSubtitle(cat.Subtitle) ? "" : cat.Subtitle;
        var dlg = new CategoryEditDialog("重命名收纳盒", cat.Title, initialSubtitle, cat.AccentHex);
        if (dlg.ShowDialog() != true) return;

        cat.Title = dlg.CategoryTitle;
        cat.Subtitle = dlg.CategorySubtitle;
        cat.AccentHex = dlg.SelectedAccentHex;

        string safeNewLeaf = SanitizeFolderName(dlg.CategoryTitle);
        string prefix = cat.FolderName.Length > 3 && char.IsDigit(cat.FolderName[0]) && char.IsDigit(cat.FolderName[1]) && cat.FolderName[2] == '_'
            ? cat.FolderName[..3]
            : "";
        string newFolderName = prefix + safeNewLeaf;
        string newFolderPath = Path.Combine(_controller.Config.DesktopHubPath, newFolderName);

        if (!string.IsNullOrWhiteSpace(safeNewLeaf) &&
            !string.Equals(oldFolderPath, newFolderPath, StringComparison.OrdinalIgnoreCase) &&
            Directory.Exists(oldFolderPath) &&
            !Directory.Exists(newFolderPath))
        {
            try
            {
                _controller.RequestCloseDrawerIfMatches(oldFolderPath);
                string oldFolderName = cat.FolderName;
                Directory.Move(oldFolderPath, newFolderPath);
                cat.FolderName = newFolderName;
                _controller.UsageStats.UpdateFolderPrefix(oldFolderPath, newFolderPath);

                // Migrate any virtual overrides pointing to oldFolderName
                foreach (var kv in System.Linq.Enumerable.ToList(_controller.Config.CategoryOverrides))
                {
                    if (string.Equals(kv.Value, oldFolderName, StringComparison.OrdinalIgnoreCase))
                        _controller.Config.CategoryOverrides[kv.Key] = newFolderName;
                }
            }
            catch { }
        }

        _controller.NotifyConfigUpdated();
    }

    private void CreateNewCategory()
    {
        var dlg = new CategoryEditDialog("新建收纳盒", "新建分类", "", "#A78BFA");
        if (dlg.ShowDialog() != true) return;

        int nextIdx = _controller.Config.Categories.Count + 1;
        string safeLeaf = SanitizeFolderName(dlg.CategoryTitle);
        if (string.IsNullOrWhiteSpace(safeLeaf)) safeLeaf = "自定义分类";
        string folderName = $"{nextIdx:00}_{safeLeaf}";
        string fullPath = Path.Combine(_controller.Config.DesktopHubPath, folderName);
        if (Directory.Exists(fullPath)) folderName = $"{nextIdx:00}_{safeLeaf}_{DateTime.Now:HHmmss}";

        _controller.Config.Categories.Add(new CategoryDef
        {
            FolderName = folderName,
            Title = dlg.CategoryTitle,
            Subtitle = dlg.CategorySubtitle,
            AccentHex = dlg.SelectedAccentHex
        });
        _controller.NotifyConfigUpdated();
    }

    private void DeleteCategoryAndReleaseToDesktop(CategoryDef cat, string folderPath)
    {
        var entries = CategoryEntryHelper.EnumerateVisibleFolderEntries(folderPath);
        var confirm = System.Windows.MessageBox.Show(
            $"确定删除收纳盒「{cat.Title}」吗？\n\n盒内现有的 {entries.Count} 个图标/文件不会被删除，将全部安全释放回桌面。",
            "删除收纳盒",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        _controller.RequestCloseDrawerIfMatches(folderPath);

        string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        int released = 0;
        foreach (var src in entries)
        {
            string name = Path.GetFileName(src);
            string dst = Path.Combine(userDesktop, name);
            if (File.Exists(dst) || Directory.Exists(dst))
            {
                string stem = Path.GetFileNameWithoutExtension(name);
                string ext = Path.GetExtension(name);
                dst = Path.Combine(userDesktop, $"{stem}_{DateTime.Now:MMdd_HHmmss}{ext}");
            }
            try
            {
                if (Directory.Exists(src)) Directory.Move(src, dst);
                else File.Move(src, dst);
                _controller.UsageStats.UpdateItemPath(src, dst);
                released++;
            }
            catch { }
        }

        if (Directory.Exists(folderPath))
        {
            try
            {
                string iniPath = Path.Combine(folderPath, "desktop.ini");
                if (File.Exists(iniPath))
                {
                    File.SetAttributes(iniPath, FileAttributes.Normal);
                    File.Delete(iniPath);
                }
                if (Directory.GetFileSystemEntries(folderPath).Length == 0)
                {
                    File.SetAttributes(folderPath, FileAttributes.Normal);
                    Directory.Delete(folderPath, false);
                }
            }
            catch { }
        }

        _controller.Config.Categories.Remove(cat);
        _controller.NotifyConfigUpdated();

        if (released > 0 && !AuroraDesk.Native.DesktopIconsHelper.AreDesktopIconsVisible())
        {
            var showIcons = System.Windows.MessageBox.Show(
                $"已删除收纳盒「{cat.Title}」，并将 {released} 个项目安全释放回桌面。\n\n当前桌面图标处于隐藏状态，是否立即恢复显示？",
                "释放完成",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information);
            if (showIcons == MessageBoxResult.Yes)
            {
                AuroraDesk.Native.DesktopIconsHelper.SetDesktopIconsVisible(true);
                _controller.Config.HideDesktopIcons = false;
                _controller.ConfigService.Save();
            }
        }
        else
        {
            ShowTransientNotice(released > 0 ? $"已删除「{cat.Title}」，释放 {released} 项至桌面" : $"已删除空收纳盒「{cat.Title}」");
        }
    }

    private static string SanitizeFolderName(string input)
    {
        foreach (char c in Path.GetInvalidFileNameChars())
        {
            input = input.Replace(c.ToString(), "");
        }
        return input.Trim();
    }

    private void MoveFilesToCategory(string[] files, string targetFolderName, string targetTitle)
    {
        int moved = 0;
        foreach (var src in files)
        {
            if (_controller.MoveItemToCategory(src, targetFolderName, out _)) moved++;
        }
        if (moved > 0)
        {
            ShowTransientNotice($"已归类 {moved} 项到「{targetTitle}」");
        }
    }

    private void PasteClipboardFilesToCategory(string destFolder)
    {
        ShowTransientNotice(ClipboardFileOperations.PasteInto(destFolder, _controller));
    }

    private void UpdateDateHeader()
    {
        string[] cnDays = ["周日", "周一", "周二", "周三", "周四", "周五", "周六"];
        DateText.Text = $"{DateTime.Now:MM/dd} · {cnDays[(int)DateTime.Now.DayOfWeek]}";
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        => WidgetWindowHelper.EnableDragMove(this, e, _controller.Config.RightHubPos, () => _controller.ConfigService.Save(), _controller.Config.LockWidgetPositions);

    private void BtnTidy_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; _controller.RunTidyDesktop(true); }
    private void BtnSearch_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; _controller.RequestSearch(); }
    private void BtnSettings_Click(object sender, MouseButtonEventArgs e) { e.Handled = true; _controller.RequestSettings(); }
}
