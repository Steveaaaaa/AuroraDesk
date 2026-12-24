using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using AuroraDesk.App.Helpers;
using AuroraDesk.Core.Helpers;
using AuroraDesk.Core.Models;
using AuroraDesk.Core.Services;
using AuroraDesk.Native;

namespace AuroraDesk.App.Windows;

public partial class WelcomeWizardWindow : Window
{
    private readonly AppController _controller;
    private readonly List<CategoryDef> _originalCategories;
    private int _step = 1;
    private bool _syncing;

    private sealed class PreviewRow
    {
        public string FileName { get; set; } = "";
        public string Source { get; set; } = "";
        public string TargetCategory { get; set; } = "";
    }

    public WelcomeWizardWindow(AppController controller)
    {
        _controller = controller;
        _originalCategories = controller.Config.Categories.Select(c => new CategoryDef
        {
            FolderName = c.FolderName,
            Title = c.Title,
            Subtitle = c.Subtitle,
            AccentHex = c.AccentHex,
            Keywords = c.Keywords,
            Extensions = c.Extensions
        }).ToList();

        InitializeComponent();
        LoadInitialState();
        UpdateStepUi();
        RefreshPreview();

        Loaded += (_, _) => DesktopWindowPin.BringAboveWidgets(this);
        Activated += (_, _) => DesktopWindowPin.TuckWidgetsBehind(this);
    }

    private void LoadInitialState()
    {
        _syncing = true;
        try
        {
            var cfg = _controller.Config;
            bool hasExisting = cfg.Initialized && _originalCategories.Count > 0;
            ChkKeepCurrentTpl.Visibility = hasExisting ? Visibility.Visible : Visibility.Collapsed;
            ChkKeepCurrentTpl.IsChecked = hasExisting;

            CmbWizTemplate.ItemsSource = ConfigService.AvailableTemplates;
            var matchedTpl = ConfigService.AvailableTemplates.FirstOrDefault(t => t.Id == cfg.TemplateId)
                             ?? ConfigService.AvailableTemplates[0];
            CmbWizTemplate.SelectedItem = matchedTpl;
            CmbWizTemplate.IsEnabled = !hasExisting;
            UpdateTemplateDesc();

            RbKeepInPlace.IsChecked = !cfg.Initialized || cfg.KeepDesktopFilesInPlace;
            RbMoveHub.IsChecked = cfg.Initialized && !cfg.KeepDesktopFilesInPlace;

            ChkWizClock.IsChecked = cfg.ShowClockWeatherWidget;
            ChkWizAudio.IsChecked = cfg.ShowAudioVisualizerWidget;
            ChkWizTelemetry.IsChecked = cfg.ShowTelemetryWidget;
            ChkWizAutoLoc.IsChecked = cfg.WeatherUseAutoLocation;
            WizManualLocPanel.IsEnabled = !cfg.WeatherUseAutoLocation;

            CmbWizCountry.ItemsSource = WeatherLocationCatalog.Countries;
            string cc = string.IsNullOrWhiteSpace(cfg.WeatherCountryCode)
                ? WeatherLocationCatalog.DetectDefaultCountryCode()
                : cfg.WeatherCountryCode;
            var country = WeatherLocationCatalog.Countries.FirstOrDefault(c =>
                string.Equals(c.Code, cc, StringComparison.OrdinalIgnoreCase)) ?? WeatherLocationCatalog.Countries[0];
            CmbWizCountry.SelectedItem = country;
            PopulateWizCities(country.Code, cfg.WeatherCity);

            CmbWizTheme.ItemsSource = ThemeCatalog.Presets;
            var activeTheme = ThemeCatalog.GetById(cfg.ThemeId);
            CmbWizTheme.SelectedItem = activeTheme;
            WizThemeDescText.Text = activeTheme.Description;

            string hex = (cfg.AccentColorHex ?? "#A78BFA").ToUpperInvariant();
            RbColPurple.IsChecked = hex == "#A78BFA" || hex is not ("#38BDF8" or "#34D399" or "#FBBF24" or "#E8799B" or "#F472B6");
            RbColBlue.IsChecked = hex == "#38BDF8";
            RbColGreen.IsChecked = hex == "#34D399";
            RbColGold.IsChecked = hex == "#FBBF24";
            RbColPink.IsChecked = hex is "#E8799B" or "#F472B6";

            ChkWizTaskbar.IsChecked = cfg.EnableTaskbarTransparency;
            ChkWizHideIcons.IsChecked = cfg.HideDesktopIcons;
            ChkWizAutoStart.IsChecked = cfg.AutoStart;
        }
        finally
        {
            _syncing = false;
        }
    }

    private void UpdateTemplateDesc()
    {
        if (ChkKeepCurrentTpl.Visibility == Visibility.Visible && ChkKeepCurrentTpl.IsChecked == true)
        {
            WizTemplateDescText.Text = $"保留现有的 {_originalCategories.Count} 个分类";
        }
        else if (CmbWizTemplate.SelectedItem is CategoryTemplateInfo tpl)
        {
            WizTemplateDescText.Text = tpl.Description;
        }
    }

    private void PopulateWizCities(string countryCode, string? preferCity)
    {
        var cities = WeatherLocationCatalog.GetCitiesForCountry(countryCode);
        CmbWizCity.ItemsSource = cities;
        CmbWizCity.SelectedItem = WeatherLocationCatalog.FindCityByName(preferCity, countryCode) ?? cities.FirstOrDefault();
    }

    private void UpdateStepUi()
    {
        StepPanel1.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel2.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel3.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        StepPanel4.Visibility = _step == 4 ? Visibility.Visible : Visibility.Collapsed;

        StyleStepPill(StepPill1, _step == 1);
        StyleStepPill(StepPill2, _step == 2);
        StyleStepPill(StepPill3, _step == 3);
        StyleStepPill(StepPill4, _step == 4);

        BtnPrev.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        BtnNext.Content = _step < 4 ? "下一步" : "完成";
    }

    private static void StyleStepPill(System.Windows.Controls.Border pill, bool active)
    {
        pill.Background = new SolidColorBrush(active
            ? System.Windows.Media.Color.FromRgb(42, 47, 77)
            : System.Windows.Media.Color.FromRgb(22, 25, 40));
        pill.BorderBrush = new SolidColorBrush(active
            ? System.Windows.Media.Color.FromRgb(139, 92, 246)
            : System.Windows.Media.Color.FromRgb(38, 45, 71));
    }

    private List<CategoryDef> GetPreviewCategories()
    {
        if (ChkKeepCurrentTpl.Visibility == Visibility.Visible && ChkKeepCurrentTpl.IsChecked == true && _originalCategories.Count > 0)
            return _originalCategories;
        string tplId = (CmbWizTemplate.SelectedItem as CategoryTemplateInfo)?.Id ?? "1";
        return ConfigService.GetTemplateCategories(tplId);
    }

    private void KeepCurrentTpl_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        CmbWizTemplate.IsEnabled = ChkKeepCurrentTpl.IsChecked != true;
        UpdateTemplateDesc();
        RefreshPreview();
    }

    private void CmbWizTemplate_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncing || !IsLoaded) return;
        UpdateTemplateDesc();
        RefreshPreview();
    }

    private void RefreshPreview()
    {
        string userDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        var tempConfig = new AppConfig
        {
            DesktopHubPath = _controller.Config.DesktopHubPath,
            Categories = GetPreviewCategories(),
            CategoryOverrides = _controller.Config.CategoryOverrides
        };

        var rows = new List<PreviewRow>();
        void Scan(string dir, string sourceLabel)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (var entry in CategoryEntryHelper.EnumerateVisibleFolderEntries(dir))
            {
                rows.Add(new PreviewRow
                {
                    FileName = Path.GetFileName(entry),
                    Source = sourceLabel,
                    TargetCategory = _controller.Classifier.ClassifyItem(entry, tempConfig)
                });
            }
        }

        Scan(userDesktop, "个人桌面");
        if (!string.Equals(userDesktop, publicDesktop, StringComparison.OrdinalIgnoreCase))
            Scan(publicDesktop, "公共桌面");

        PreviewHeader.Text = rows.Count > 0
            ? $"检测到 {rows.Count} 个桌面项目，分类预览如下："
            : "当前桌面没有待分类的新项目。";
        PreviewGrid.ItemsSource = rows;
    }

    private void WizAutoLoc_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncing) return;
        WizManualLocPanel.IsEnabled = ChkWizAutoLoc.IsChecked != true;
    }

    private void CmbWizCountry_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncing || CmbWizCountry.SelectedItem is not WeatherCountry country) return;
        PopulateWizCities(country.Code, null);
    }

    private void CmbWizTheme_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_syncing || CmbWizTheme.SelectedItem is not ThemePreset theme) return;
        WizThemeDescText.Text = theme.Description;
        if (theme.Id == "sakura-cream") RbColPink.IsChecked = true;
        else if (theme.Id is "starlight-lilac" or "aurora-glass") RbColPurple.IsChecked = true;
        else if (theme.Id == "tactical-hud") RbColBlue.IsChecked = true;
    }

    private void BtnPrev_Click(object sender, RoutedEventArgs e)
    {
        if (_step > 1) { _step--; UpdateStepUi(); }
    }

    private void BtnSkip_Click(object sender, RoutedEventArgs e)
    {
        _controller.Config.Initialized = true;
        _controller.Config.OnboardingVersion = AppConfig.CurrentOnboardingVersion;
        _controller.ConfigService.Save();
        DialogResult = false;
        Close();
    }

    private void BtnNext_Click(object sender, RoutedEventArgs e)
    {
        if (_step < 4)
        {
            _step++;
            UpdateStepUi();
            return;
        }
        FinishWizard();
    }

    private void FinishWizard()
    {
        var cfg = _controller.Config;
        bool keepCurrent = ChkKeepCurrentTpl.Visibility == Visibility.Visible && ChkKeepCurrentTpl.IsChecked == true;
        if (!keepCurrent)
        {
            string tpl = (CmbWizTemplate.SelectedItem as CategoryTemplateInfo)?.Id ?? "1";
            cfg.TemplateId = tpl;
            cfg.Categories = ConfigService.GetTemplateCategories(tpl);
        }

        cfg.KeepDesktopFilesInPlace = RbKeepInPlace.IsChecked == true;
        cfg.IncludePublicDesktop = true;

        cfg.ShowClockWeatherWidget = ChkWizClock.IsChecked == true;
        cfg.ShowAudioVisualizerWidget = ChkWizAudio.IsChecked == true;
        cfg.ShowTelemetryWidget = ChkWizTelemetry.IsChecked == true;
        cfg.LockWidgetPositions = true;

        cfg.WeatherUseAutoLocation = ChkWizAutoLoc.IsChecked == true;
        if (CmbWizCity.SelectedItem is WeatherCityOption city)
        {
            cfg.WeatherCountryCode = city.CountryCode;
            cfg.WeatherCity = city.City;
            cfg.WeatherLatitude = city.Latitude;
            cfg.WeatherLongitude = city.Longitude;
        }

        var chosenTheme = CmbWizTheme.SelectedItem as ThemePreset ?? ThemeCatalog.GetById(cfg.ThemeId);
        bool themeChanged = !string.Equals(cfg.ThemeId, chosenTheme.Id, StringComparison.OrdinalIgnoreCase);
        cfg.ThemeId = chosenTheme.Id;
        if (themeChanged) cfg.GlassOpacity = chosenTheme.DefaultGlassOpacity;

        cfg.AccentColorHex = chosenTheme.Id is "ink-paper" or "tactical-hud" or "starlight-lilac" && themeChanged
            ? chosenTheme.DefaultAccentHex
            : (RbColBlue.IsChecked == true ? "#38BDF8"
                : RbColGreen.IsChecked == true ? "#34D399"
                : RbColGold.IsChecked == true ? "#FBBF24"
                : RbColPink.IsChecked == true ? "#E8799B"
                : "#A78BFA");

        cfg.EnableTaskbarTransparency = ChkWizTaskbar.IsChecked == true;
        cfg.HideDesktopIcons = ChkWizHideIcons.IsChecked == true;
        cfg.AutoStart = ChkWizAutoStart.IsChecked == true;
        cfg.Initialized = true;
        cfg.OnboardingVersion = AppConfig.CurrentOnboardingVersion;

        _controller.ConfigService.EnsureCategoryFolders();

        if (!cfg.KeepDesktopFilesInPlace)
        {
            _controller.BackupRestore.TidyDesktop(cfg, _controller.Classifier);
        }

        DesktopIconsHelper.SetSystemIconsHidden(cfg.HideDesktopIcons);
        DesktopIconsHelper.SetDesktopIconsVisible(!cfg.HideDesktopIcons);
        _controller.ApplyAutostart(cfg.AutoStart);
        _controller.NotifyConfigUpdated();
        if (themeChanged) _controller.RequestThemeLayout();
        DialogResult = true;
        Close();
    }
}