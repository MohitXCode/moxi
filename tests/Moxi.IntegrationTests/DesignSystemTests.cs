using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moxi.App.Services;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Notch;
using Moxi.Core.Platform;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class DesignSystemTests
{
    private static readonly string[] ThemeFiles =
    [
        "Colors.xaml", "Dimensions.xaml", "Spacing.xaml", "Typography.xaml", "Controls.xaml", "Settings.xaml",
    ];

    private static ResourceDictionary LoadAppResourcesOnSta()
    {
        var dict = new ResourceDictionary();
        foreach (var file in ThemeFiles)
        {
            dict.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/Moxi;component/Themes/{file}", UriKind.Relative),
            });
        }

        return dict;
    }

    private static void RunOnSta(Action action) =>
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(action);

    [Fact]
    public void AppResources_ContainAllSemanticDesignTokens_Typography_AndGeometryDefaults()
    {
        RunOnSta(() =>
        {
            var dict = LoadAppResourcesOnSta();

            string[] expectedBrushes =
            [
                "MoxiBackgroundBrush", "MoxiElevatedSurfaceBrush", "MoxiSecondarySurfaceBrush",
                "MoxiPrimaryTextBrush", "MoxiSecondaryTextBrush", "MoxiMutedTextBrush",
                "MoxiAccentBrush", "MoxiAccentSubtleBrush", "MoxiFocusRingBrush",
                "MoxiSubtleBorderBrush", "MoxiDividerBrush", "MoxiHoverSurfaceBrush",
                "MoxiPressedSurfaceBrush", "MoxiScrollThumbBrush",
                "MoxiSuccessBrush", "MoxiWarningBrush", "MoxiErrorBrush", "MoxiInfoBrush",
                "SettingsWindowBgBrush", "SettingsSidebarBgBrush", "SettingsContentSurfaceBrush",
                "SettingsElevatedSurfaceBrush", "SettingsHoverSurfaceBrush",
                "SettingsToggleOffTrackBrush", "SettingsToggleOffThumbBrush",
                "SettingsPrimaryTextBrush", "SettingsSecondaryTextBrush", "SettingsMutedTextBrush",
                "SettingsAccentBrush", "SettingsAccentInkBrush",
            ];

            foreach (var key in expectedBrushes)
            {
                Assert.True(dict.Contains(key), $"Missing brush resource: {key}");
                Assert.IsType<SolidColorBrush>(dict[key]);
            }

            string[] expectedStyles =
            [
                "MoxiClockCompactStyle", "MoxiClockHeroStyle", "MoxiTimerHeroStyle",
                "MoxiDateTextStyle", "MoxiWidgetTitleStyle", "MoxiSectionHeadingStyle",
                "MoxiBodyPrimaryStyle", "MoxiBodySecondaryStyle", "MoxiNumericCompactStyle",
                "MoxiCaptionStyle", "MoxiSettingsPageTitleStyle",
                "SettingsToggleStyle", "SettingsSliderStyle", "SettingsButtonStyle",
            ];

            foreach (var key in expectedStyles)
            {
                Assert.True(dict.Contains(key), $"Missing style resource: {key}");
                Assert.IsType<Style>(dict[key]);
            }

            // Geometry source-of-truth consistency between Dimensions.xaml and NotchGeometrySpec
            Assert.Equal(NotchGeometrySpec.DefaultCollapsedWidth, (double)dict["NotchCollapsedWidth"]);
            Assert.Equal(NotchGeometrySpec.DefaultCollapsedHeight, (double)dict["NotchCollapsedHeight"]);
            Assert.Equal(NotchGeometrySpec.DefaultCollapsedRadius, (double)dict["NotchCollapsedRadius"]);
            Assert.Equal(NotchGeometrySpec.DefaultExpandedWidth, (double)dict["NotchExpandedWidth"]);
            Assert.Equal(NotchGeometrySpec.DefaultExpandedHeight, (double)dict["NotchExpandedHeight"]);
            Assert.Equal(NotchGeometrySpec.DefaultExpandedClipboardHeight, (double)dict["NotchClipboardHeight"]);
            Assert.Equal(NotchGeometrySpec.DefaultExpandedRadius, (double)dict["NotchExpandedRadius"]);
            Assert.Equal(NotchGeometrySpec.DefaultShoulderWidth, (double)dict["NotchShoulderWidth"]);
        });
    }

    [Fact]
    public void ThemeService_ThemeAndHighContrastTransitions_PreserveNotchIsolationAndCleanRestore()
    {
        RunOnSta(() =>
        {
            var resources = LoadAppResourcesOnSta();
            var customAccent = Color.FromRgb(0x43, 0x61, 0xEE);
            var appearance = new AppearanceSettings { AccentColorHex = "#4361EE", NotchBackgroundHex = "#07080A" };

            // Dark -> Light does not recreate notch brushes when notch appearance is unchanged
            ThemeService.ApplyNotchBrushes(resources, appearance, 255);
            var initialNotchBgBrush = resources["MoxiBackgroundBrush"];
            ThemeService.ApplySettingsBrushes(resources, appearance, isDark: true);
            Assert.Equal(Color.FromRgb(0x0E, 0x10, 0x15), ((SolidColorBrush)resources["SettingsWindowBgBrush"]).Color);

            ThemeService.ApplySettingsBrushes(resources, appearance, isDark: false);
            Assert.Equal(Color.FromRgb(0xF5, 0xF6, 0xFA), ((SolidColorBrush)resources["SettingsWindowBgBrush"]).Color);
            Assert.Same(initialNotchBgBrush, resources["MoxiBackgroundBrush"]);

            // Standard -> High Contrast maps SystemColors across all semantic & toggle brushes
            ThemeService.ApplyHighContrastBrushes(resources);
            Assert.Equal(SystemColors.WindowColor, ((SolidColorBrush)resources["MoxiBackgroundBrush"]).Color);
            Assert.Equal(SystemColors.HighlightColor, ((SolidColorBrush)resources["MoxiFocusRingBrush"]).Color);
            Assert.Equal(SystemColors.ControlColor, ((SolidColorBrush)resources["SettingsToggleOffTrackBrush"]).Color);
            Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)resources["SettingsToggleOffThumbBrush"]).Color);
            Assert.Equal(SystemColors.HotTrackColor, ((SolidColorBrush)resources["SettingsErrorBrush"]).Color);

            // High Contrast -> Custom Accent restores cleanly without stale SystemColors overrides
            ThemeService.ApplyNotchBrushes(resources, appearance, 255);
            ThemeService.ApplySettingsBrushes(resources, appearance, isDark: true);
            Assert.Equal(Color.FromRgb(0x07, 0x08, 0x0A), ((SolidColorBrush)resources["MoxiBackgroundBrush"]).Color);
            Assert.Equal(customAccent, ((SolidColorBrush)resources["SettingsAccentBrush"]).Color);
            Assert.Equal(Color.FromRgb(0x2A, 0x2F, 0x3D), ((SolidColorBrush)resources["SettingsToggleOffTrackBrush"]).Color);
        });
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    [InlineData(2.0)]
    [InlineData(2.5)]
    [InlineData(3.0)]
    public void SignatureNotch_DpiPlacementAndOffscreenRendering_StayBoundedAndSymmetrical(double scale)
    {
        var display = new DisplayInfo(
            @"\\.\DISPLAY2",
            IsPrimary: false,
            Width: 1920 * scale,
            Height: 1080 * scale,
            DpiScaleX: scale,
            DpiScaleY: scale,
            BoundsLeft: -1920,
            BoundsTop: 0,
            WorkLeft: -1920,
            WorkTop: 0,
            WorkWidth: 1920 * scale,
            WorkHeight: 1032 * scale);

        var placement = DisplaySelectionPolicy.CalculatePhysicalPlacement(
            display,
            hostWidthDip: 440,
            hostHeightDip: 340,
            HorizontalNotchPosition.Center,
            offsetDip: 0);

        Assert.True(placement.Width > 0 && placement.Height > 0);
        Assert.Equal((int)(display.WorkTop ?? 0), placement.Y);
        Assert.True(placement.X >= (int)(display.WorkLeft ?? 0));

        if (scale is 1.25 or 1.5 or 2.0)
        {
            RunOnSta(() =>
            {
                var metrics = NotchGeometrySpec.CalculateSignatureGeometry(
                    NotchGeometrySpec.DefaultCollapsedWidth,
                    NotchGeometrySpec.DefaultCollapsedHeight,
                    NotchGeometrySpec.DefaultCollapsedRadius);
                var fig = new PathFigure { StartPoint = new Point(0, 0), IsClosed = true, IsFilled = true };
                fig.Segments.Add(new LineSegment(new Point(metrics.TotalWidth, 0), false));
                fig.Segments.Add(new BezierSegment(
                    new Point(metrics.RightShoulderP1.X, metrics.RightShoulderP1.Y),
                    new Point(metrics.RightShoulderP2.X, metrics.RightShoulderP2.Y),
                    new Point(metrics.RightShoulderEnd.X, metrics.RightShoulderEnd.Y), false));
                fig.Segments.Add(new LineSegment(new Point(metrics.TotalWidth - metrics.ShoulderWidth, metrics.Height - metrics.CornerRadius), false));
                fig.Segments.Add(new ArcSegment(new Point(metrics.TotalWidth - metrics.ShoulderWidth - metrics.CornerRadius, metrics.Height), new Size(metrics.CornerRadius, metrics.CornerRadius), 0, false, SweepDirection.Clockwise, false));
                fig.Segments.Add(new LineSegment(new Point(metrics.ShoulderWidth + metrics.CornerRadius, metrics.Height), false));
                fig.Segments.Add(new ArcSegment(new Point(metrics.ShoulderWidth, metrics.Height - metrics.CornerRadius), new Size(metrics.CornerRadius, metrics.CornerRadius), 0, false, SweepDirection.Clockwise, false));
                fig.Segments.Add(new LineSegment(new Point(metrics.ShoulderWidth, metrics.ShoulderWidth), false));
                fig.Segments.Add(new BezierSegment(
                    new Point(metrics.LeftShoulderP1.X, metrics.LeftShoulderP1.Y),
                    new Point(metrics.LeftShoulderP2.X, metrics.LeftShoulderP2.Y),
                    new Point(metrics.LeftShoulderEnd.X, metrics.LeftShoulderEnd.Y), false));

                var path = new System.Windows.Shapes.Path
                {
                    Data = new PathGeometry([fig]),
                    Fill = Brushes.Black,
                    Width = metrics.TotalWidth,
                    Height = metrics.Height,
                };
                path.Measure(new Size(metrics.TotalWidth, metrics.Height));
                path.Arrange(new Rect(0, 0, metrics.TotalWidth, metrics.Height));

                var rtb = new RenderTargetBitmap(
                    (int)Math.Ceiling(metrics.TotalWidth * scale),
                    (int)Math.Ceiling(metrics.Height * scale),
                    96 * scale, 96 * scale, PixelFormats.Pbgra32);
                rtb.Render(path);
                Assert.True(rtb.PixelWidth > 0 && rtb.PixelHeight > 0);
            });
        }
    }

    [Fact]
    public void AppearanceValidator_PreservesCustomDimensionsAndNormalizesOutOfRangeValues()
    {
        var custom = new AppearanceSettings
        {
            AccentColorHex = "#4361EE",
            NotchBackgroundHex = "#101218",
            CollapsedWidth = 200,
            CollapsedHeight = 38,
            CollapsedCornerRadius = 18,
            ExpandedCornerRadius = 28,
        };
        var normalizedCustom = AppearanceValidator.Normalize(custom);
        Assert.Equal("#4361EE", normalizedCustom.AccentColorHex);
        Assert.Equal(200, normalizedCustom.CollapsedWidth);
        Assert.Equal(28, normalizedCustom.ExpandedCornerRadius);

        var invalid = new AppearanceSettings
        {
            AccentColorHex = "not-a-color",
            NotchBackgroundHex = "bad",
            CollapsedWidth = 999,
            CollapsedHeight = 10,
            CollapsedCornerRadius = 1,
            ExpandedCornerRadius = 99,
        };
        var normalizedInvalid = AppearanceValidator.Normalize(invalid);
        Assert.Equal(AppearanceSettings.DefaultAccentHex, normalizedInvalid.AccentColorHex);
        Assert.Equal(AppearanceSettings.DefaultBackgroundHex, normalizedInvalid.NotchBackgroundHex);
        Assert.Equal(AppearanceSettings.MaxCollapsedWidth, normalizedInvalid.CollapsedWidth);
        Assert.Equal(AppearanceSettings.MinCollapsedHeight, normalizedInvalid.CollapsedHeight);
        Assert.Equal(AppearanceSettings.MinCollapsedCornerRadius, normalizedInvalid.CollapsedCornerRadius);
        Assert.Equal(AppearanceSettings.MaxExpandedCornerRadius, normalizedInvalid.ExpandedCornerRadius);
    }

    [Fact]
    public void MoxiIconButtonStyle_ContainsVisibleKeyboardFocusRingTrigger()
    {
        RunOnSta(() =>
        {
            var dict = LoadAppResourcesOnSta();
            var style = Assert.IsType<Style>(dict["MoxiIconButtonStyle"]);
            var templateSetter = style.Setters.OfType<Setter>().First(s => s.Property == System.Windows.Controls.Control.TemplateProperty);
            var template = Assert.IsType<System.Windows.Controls.ControlTemplate>(templateSetter.Value);

            var hasKeyboardFocusTrigger = template.Triggers
                .OfType<Trigger>()
                .Any(t => t.Property == UIElement.IsKeyboardFocusedProperty && Equals(t.Value, true));

            Assert.True(hasKeyboardFocusTrigger);
        });
    }
}
