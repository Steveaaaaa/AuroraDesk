using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using AuroraDesk.Core.Models;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;

namespace AuroraDesk.App.Helpers;

public sealed record DesktopLayoutPositions(
    Point LeftSystem,
    Point LeftRecent,
    Point LeftMost,
    Point RightHub,
    Point ClockWeather,
    Point AudioVisualizer,
    Point Telemetry);

public static class ThemeManager
{
    private const string OrnamentLayerName = "AuroraThemeOrnamentLayer";

    public static ThemePreset GetActive(AppConfig cfg) => ThemeCatalog.GetById(cfg.ThemeId);

    public static Color ParseColor(string hex, string fallback = "#A78BFA")
    {
        try { return (Color)ColorConverter.ConvertFromString(hex); }
        catch { return (Color)ColorConverter.ConvertFromString(fallback); }
    }

    public static SolidColorBrush CreateBrush(string hex, string fallback = "#A78BFA")
    {
        var b = new SolidColorBrush(ParseColor(hex, fallback));
        b.Freeze();
        return b;
    }

    public static FontFamily CreateFont(string familyList)
    {
        try { return new FontFamily(familyList); }
        catch { return new FontFamily("Microsoft YaHei UI"); }
    }

    public static Color GetPanelBaseColor(AppConfig cfg)
    {
        var preset = GetActive(cfg);
        var baseCol = ParseColor(preset.PanelBaseHex, "#0E0E18");
        if (preset.IsLightTheme) return baseCol;

        var accent = ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex);
        double tintFactor = preset.ChromeStyle == ThemeChromeStyle.StarlightLilac ? 0.065 : 0.05;
        return Color.FromRgb(
            (byte)Math.Clamp(baseCol.R + accent.R * tintFactor, 0, 255),
            (byte)Math.Clamp(baseCol.G + accent.G * tintFactor, 0, 255),
            (byte)Math.Clamp(baseCol.B + accent.B * tintFactor, 0, 255));
    }

    public static Brush CreatePanelBackground(AppConfig cfg, double? opacityOverride = null)
    {
        var preset = GetActive(cfg);
        double op = Math.Clamp(opacityOverride ?? cfg.GlassOpacity, 0.14, 0.92);
        byte alpha = (byte)Math.Clamp((int)Math.Round(op * 255), 32, 238);
        var baseCol = GetPanelBaseColor(cfg);

        if (preset.ChromeStyle == ThemeChromeStyle.SakuraCream)
        {
            var topCol = Color.FromArgb((byte)Math.Min(248, alpha + 18), 255, 249, 251);
            var botCol = Color.FromArgb(alpha, 248, 232, 238);
            var grad = new LinearGradientBrush(topCol, botCol, new Point(0, 0), new Point(0.25, 1));
            grad.Freeze();
            return grad;
        }

        if (preset.ChromeStyle == ThemeChromeStyle.StarlightLilac)
        {
            var topCol = Color.FromArgb((byte)Math.Min(245, alpha + 18), 34, 24, 52);
            var botCol = Color.FromArgb(alpha, 18, 13, 32);
            var grad = new LinearGradientBrush(topCol, botCol, new Point(0, 0), new Point(0.2, 1));
            grad.Freeze();
            return grad;
        }

        if (preset.ChromeStyle == ThemeChromeStyle.InkPaper)
        {
            var topCol = Color.FromArgb((byte)Math.Min(246, alpha + 14), 250, 246, 238);
            var botCol = Color.FromArgb(alpha, baseCol.R, baseCol.G, baseCol.B);
            var grad = new LinearGradientBrush(topCol, botCol, new Point(0, 0), new Point(0, 1));
            grad.Freeze();
            return grad;
        }

        var solid = new SolidColorBrush(Color.FromArgb(alpha, baseCol.R, baseCol.G, baseCol.B));
        solid.Freeze();
        return solid;
    }

    public static Brush CreateWindowBorderBrush(AppConfig cfg)
    {
        var preset = GetActive(cfg);
        var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.3, 1) };
        grad.GradientStops.Add(new GradientStop(ParseColor(preset.BorderTopHex), 0.0));
        grad.GradientStops.Add(new GradientStop(ParseColor(preset.BorderMidHex), 0.48));
        grad.GradientStops.Add(new GradientStop(ParseColor(preset.BorderBottomHex), 1.0));
        grad.Freeze();
        return grad;
    }

    public static void ApplyGlobalThemeResources(AppConfig cfg)
    {
        var app = System.Windows.Application.Current;
        if (app == null) return;

        var preset = GetActive(cfg);
        var accent = ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex);

        app.Resources["GlassWindowBorderBrush"] = CreateWindowBorderBrush(cfg);

        var cardBg = new LinearGradientBrush(ParseColor(preset.CardBgTopHex), ParseColor(preset.CardBgBottomHex), new Point(0, 0), new Point(0, 1));
        cardBg.Freeze();
        app.Resources["GlassCardBgBrush"] = cardBg;

        var cardHoverBg = new LinearGradientBrush(ParseColor(preset.CardHoverTopHex), ParseColor(preset.CardHoverBottomHex), new Point(0, 0), new Point(0, 1));
        cardHoverBg.Freeze();
        app.Resources["GlassCardHoverBgBrush"] = cardHoverBg;

        var cardBorder = new LinearGradientBrush(ParseColor(preset.CardBorderTopHex), ParseColor(preset.CardBorderBottomHex), new Point(0, 0), new Point(0, 1));
        cardBorder.Freeze();
        app.Resources["GlassCardBorderBrush"] = cardBorder;

        var hoverBorder = new LinearGradientBrush(
            Color.FromArgb(190, accent.R, accent.G, accent.B),
            Color.FromArgb(95, accent.R, accent.G, accent.B),
            new Point(0, 0), new Point(0, 1));
        hoverBorder.Freeze();
        app.Resources["GlassCardHoverBorderBrush"] = hoverBorder;

        var shadow = new DropShadowEffect
        {
            Color = ParseColor(preset.TextShadowHex, "#080A14"),
            BlurRadius = preset.IsLightTheme ? 3 : 4,
            ShadowDepth = preset.IsLightTheme ? 0.5 : 1,
            Direction = 270,
            Opacity = preset.IsLightTheme ? 0.48 : 0.72
        };
        shadow.Freeze();
        app.Resources["TextLegibilityShadow"] = shadow;
    }

    public static void ApplyPanelChrome(Border rootBorder, AppConfig cfg, bool setBackground = true, double? opacityOverride = null)
    {
        var preset = GetActive(cfg);
        rootBorder.CornerRadius = new CornerRadius(preset.WindowCornerRadius);
        rootBorder.BorderBrush = CreateWindowBorderBrush(cfg);
        rootBorder.BorderThickness = new Thickness(preset.ChromeStyle == ThemeChromeStyle.SakuraCream ? 1.2 : 1.0);

        if (setBackground)
        {
            rootBorder.Background = CreatePanelBackground(cfg, opacityOverride);
        }

        if (rootBorder.Child is not Grid rootGrid) return;

        Grid? ornamentLayer = null;
        foreach (UIElement child in rootGrid.Children)
        {
            if (child is Grid g && g.Name == OrnamentLayerName)
            {
                ornamentLayer = g;
                break;
            }
        }

        if (ornamentLayer == null)
        {
            ornamentLayer = new Grid
            {
                Name = OrnamentLayerName,
                IsHitTestVisible = false
            };
            if (rootGrid.RowDefinitions.Count > 1) Grid.SetRowSpan(ornamentLayer, rootGrid.RowDefinitions.Count);
            if (rootGrid.ColumnDefinitions.Count > 1) Grid.SetColumnSpan(ornamentLayer, rootGrid.ColumnDefinitions.Count);
            System.Windows.Controls.Panel.SetZIndex(ornamentLayer, 99);
            rootGrid.Children.Add(ornamentLayer);
        }

        var pad = rootBorder.Padding;
        ornamentLayer.Margin = new Thickness(-pad.Left, -pad.Top, -pad.Right, -pad.Bottom);
        ornamentLayer.Children.Clear();

        switch (preset.ChromeStyle)
        {
            case ThemeChromeStyle.TacticalHud:
                BuildTacticalHudOrnaments(ornamentLayer, cfg, preset);
                break;
            case ThemeChromeStyle.InkPaper:
                BuildInkPaperOrnaments(ornamentLayer);
                break;
            case ThemeChromeStyle.SakuraCream:
                BuildSoftSheenHighlight(ornamentLayer, Color.FromArgb(130, 255, 255, 255), preset.WindowCornerRadius);
                break;
            case ThemeChromeStyle.StarlightLilac:
                BuildSoftSheenHighlight(ornamentLayer, Color.FromArgb(72, 249, 168, 212), preset.WindowCornerRadius);
                break;
        }
    }

    private static void BuildSoftSheenHighlight(Grid host, Color topGlow, double cornerRadius)
    {
        var sheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        sheen.GradientStops.Add(new GradientStop(topGlow, 0.0));
        sheen.GradientStops.Add(new GradientStop(Color.FromArgb(0, topGlow.R, topGlow.G, topGlow.B), 0.16));
        sheen.Freeze();

        host.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(Math.Max(0, cornerRadius - 1)),
            Background = sheen,
            Margin = new Thickness(0.5)
        });
    }

    private static void BuildTacticalHudOrnaments(Grid host, AppConfig cfg, ThemePreset preset)
    {
        var accent = ParseColor(cfg.AccentColorHex, preset.DefaultAccentHex);
        var amber = ParseColor(preset.SecondaryAccentHex, "#F59E0B");
        var reticleBrush = new SolidColorBrush(Color.FromArgb(220, accent.R, accent.G, accent.B));
        reticleBrush.Freeze();
        var amberBrush = new SolidColorBrush(Color.FromArgb(190, amber.R, amber.G, amber.B));
        amberBrush.Freeze();

        UIElement CreateCornerReticle(double sx, double sy, System.Windows.HorizontalAlignment ha, VerticalAlignment va)
        {
            var c = new Canvas
            {
                Width = 9,
                Height = 9,
                HorizontalAlignment = ha,
                VerticalAlignment = va,
                Margin = new Thickness(1),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new ScaleTransform(sx, sy)
            };
            c.Children.Add(new Path
            {
                Data = Geometry.Parse("M 0.5,8.5 L 0.5,0.5 L 8.5,0.5"),
                Stroke = reticleBrush,
                StrokeThickness = 1.4
            });
            return c;
        }

        host.Children.Add(CreateCornerReticle(1, 1, System.Windows.HorizontalAlignment.Left, VerticalAlignment.Top));
        host.Children.Add(CreateCornerReticle(-1, 1, System.Windows.HorizontalAlignment.Right, VerticalAlignment.Top));
        host.Children.Add(CreateCornerReticle(1, -1, System.Windows.HorizontalAlignment.Left, VerticalAlignment.Bottom));
        host.Children.Add(CreateCornerReticle(-1, -1, System.Windows.HorizontalAlignment.Right, VerticalAlignment.Bottom));

        var ticks = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 14, 0)
        };
        ticks.Children.Add(new Rectangle { Width = 8, Height = 1.5, Fill = reticleBrush, Margin = new Thickness(0, 0, 3, 0) });
        ticks.Children.Add(new Rectangle { Width = 3.5, Height = 1.5, Fill = amberBrush });
        host.Children.Add(ticks);
    }

    private static void BuildInkPaperOrnaments(Grid host)
    {
        host.Children.Add(new Border
        {
            Width = 5,
            Height = 5,
            CornerRadius = new CornerRadius(0.8),
            Background = CreateBrush("#CCC83E37"),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 8, 8, 0)
        });
    }

    public static void StyleHeader(Border? accentBar, TextBlock titleText, AppConfig cfg, string? overrideAccentHex = null)
    {
        var preset = GetActive(cfg);
        var accentBrush = CreateBrush(overrideAccentHex ?? cfg.AccentColorHex, preset.DefaultAccentHex);

        titleText.FontFamily = CreateFont(preset.TitleFont);
        titleText.Foreground = CreateBrush(preset.TextPrimaryHex);
        titleText.FontWeight = preset.ChromeStyle is ThemeChromeStyle.SakuraCream or ThemeChromeStyle.StarlightLilac or ThemeChromeStyle.InkPaper
            ? FontWeights.SemiBold
            : FontWeights.Bold;

        if (accentBar == null) return;
        accentBar.RenderTransform = null;
        accentBar.BorderThickness = new Thickness(0);
        accentBar.BorderBrush = Brushes.Transparent;

        switch (preset.ChromeStyle)
        {
            case ThemeChromeStyle.SakuraCream:
                accentBar.Width = 7;
                accentBar.Height = 7;
                accentBar.CornerRadius = new CornerRadius(3.5);
                accentBar.Background = accentBrush;
                accentBar.BorderBrush = CreateBrush("#80F5B8B0");
                accentBar.BorderThickness = new Thickness(1.2);
                accentBar.Margin = new Thickness(0, 0, 8, 0);
                break;

            case ThemeChromeStyle.StarlightLilac:
                var dotGrad = new LinearGradientBrush(
                    ParseColor("#F9A8D4"),
                    ParseColor(overrideAccentHex ?? cfg.AccentColorHex, "#C4B5FD"),
                    new Point(0, 0), new Point(1, 1));
                dotGrad.Freeze();
                accentBar.Width = 6.5;
                accentBar.Height = 6.5;
                accentBar.CornerRadius = new CornerRadius(3.25);
                accentBar.Background = dotGrad;
                accentBar.Margin = new Thickness(0, 0, 8, 0);
                break;

            case ThemeChromeStyle.InkPaper:
                accentBar.Width = 6;
                accentBar.Height = 6;
                accentBar.CornerRadius = new CornerRadius(1);
                accentBar.Background = CreateBrush(preset.DefaultAccentHex, "#C83E37");
                accentBar.Margin = new Thickness(0, 0, 8, 0);
                break;

            case ThemeChromeStyle.TacticalHud:
                accentBar.Width = 2.5;
                accentBar.Height = 13;
                accentBar.CornerRadius = new CornerRadius(0);
                accentBar.Background = accentBrush;
                accentBar.Margin = new Thickness(0, 0, 8, 0);
                break;

            default:
                accentBar.Width = 3;
                accentBar.Height = 14;
                accentBar.CornerRadius = new CornerRadius(1.5);
                accentBar.Background = accentBrush;
                accentBar.Margin = new Thickness(0, 0, 7, 0);
                break;
        }
    }

    public static DesktopLayoutPositions ComputeLayout(ThemeLayoutStyle layout, Rect wa)
    {
        const double leftW = 222;
        const double rightW = 254;
        const double clockW = 440;
        const double visW = 548;
        const double visH = 152;
        const double telW = 396;
        const double telH = 106;

        return layout switch
        {
            ThemeLayoutStyle.SakuraDream => new DesktopLayoutPositions(
                LeftSystem: new Point(wa.Left + 24, wa.Top + 40),
                LeftRecent: new Point(wa.Left + 24, wa.Top + 216),
                LeftMost: new Point(wa.Left + 24, wa.Top + 396),
                RightHub: new Point(Math.Max(300, wa.Right - rightW - 24), wa.Top + 40),
                ClockWeather: new Point(wa.Left + (wa.Width - clockW) / 2, wa.Top + 34),
                AudioVisualizer: new Point(wa.Left + (wa.Width - visW) / 2, wa.Bottom - visH - 12),
                Telemetry: new Point(wa.Left + 24, wa.Bottom - telH - 14)),

            ThemeLayoutStyle.LilacHorizon => new DesktopLayoutPositions(
                LeftSystem: new Point(wa.Left + 20, wa.Bottom - 164 - 14),
                LeftRecent: new Point(wa.Left + 20 + leftW + 10, wa.Bottom - 168 - 14),
                LeftMost: new Point(wa.Left + 20, wa.Bottom - 164 - 14 - 168 - 12),
                RightHub: new Point(Math.Max(300, wa.Right - rightW - 18), wa.Top + 32),
                ClockWeather: new Point(wa.Left + (wa.Width - clockW) / 2, wa.Top + 30),
                AudioVisualizer: new Point(Math.Min(wa.Right - rightW - 28 - visW, Math.Max(wa.Left + 20 + (leftW + 10) * 2 + 12, wa.Left + (wa.Width - visW) / 2)), wa.Bottom - visH - 14),
                Telemetry: new Point(wa.Left + 20, wa.Top + 24)),

            ThemeLayoutStyle.InkZenRight => new DesktopLayoutPositions(
                LeftSystem: new Point(Math.Max(wa.Left + 20, wa.Right - rightW - 20 - 14 - leftW), wa.Top + 32),
                LeftRecent: new Point(Math.Max(wa.Left + 20, wa.Right - rightW - 20 - 14 - leftW), wa.Top + 208),
                LeftMost: new Point(Math.Max(wa.Left + 20, wa.Right - rightW - 20 - 14 - leftW), wa.Top + 388),
                RightHub: new Point(Math.Max(300, wa.Right - rightW - 20), wa.Top + 32),
                ClockWeather: new Point(wa.Left + 34, wa.Top + 36),
                AudioVisualizer: new Point(wa.Left + (wa.Width - visW) / 2, wa.Bottom - visH - 14),
                Telemetry: new Point(wa.Left + 34, wa.Bottom - telH - 16)),

            ThemeLayoutStyle.TacticalCockpit => new DesktopLayoutPositions(
                LeftSystem: new Point(wa.Left + 24, wa.Top + 206),
                LeftRecent: new Point(wa.Left + 24, wa.Top + 382),
                LeftMost: new Point(wa.Left + 24, wa.Top + 562),
                RightHub: new Point(Math.Max(300, wa.Right - rightW - 20), wa.Top + 24),
                ClockWeather: new Point(wa.Left + 24, wa.Top + 18),
                AudioVisualizer: new Point(wa.Left + (wa.Width - visW) / 2, wa.Bottom - visH - 12),
                Telemetry: new Point(Math.Max(wa.Left + clockW + 20, wa.Right - rightW - 20 - telW - 18), wa.Top + 24)),

            _ => new DesktopLayoutPositions(
                LeftSystem: new Point(wa.Left + 20, wa.Top + 32),
                LeftRecent: new Point(wa.Left + 20, wa.Top + 208),
                LeftMost: new Point(wa.Left + 20, wa.Top + 388),
                RightHub: new Point(Math.Max(300, wa.Right - rightW - 20), wa.Top + 32),
                ClockWeather: new Point(wa.Left + (wa.Width - clockW) / 2, wa.Top + 44),
                AudioVisualizer: new Point(wa.Left + (wa.Width - visW) / 2, wa.Bottom - visH - 10),
                Telemetry: new Point(wa.Left + 24, wa.Bottom - telH - 14))
        };
    }
}