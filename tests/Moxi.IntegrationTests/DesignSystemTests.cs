using System.Windows;
using System.Windows.Media;
using Moxi.App.Services;
using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class DesignSystemTests
{
    private static readonly string[] ThemeFiles =
    [
        "Colors.xaml", "Dimensions.xaml", "Spacing.xaml", "Typography.xaml", "Controls.xaml", "Settings.xaml",
    ];

    [Fact]
    public void AppResources_ContainAllSemanticDesignTokensAndTypographyStyles()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    try
                    {
                        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    }
                    catch (InvalidOperationException)
                    {
                        // Another parallel test class already initialized or shut down the AppDomain Application.
                    }
                }

                var dict = new ResourceDictionary();
                foreach (var file in ThemeFiles)
                {
                    dict.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"/Moxi;component/Themes/{file}", UriKind.Relative),
                    });
                }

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
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    [Fact]
    public void ThemeService_HighContrastOverride_MapsSemanticAndToggleBrushes()
    {
        var resources = new ResourceDictionary();
        ThemeService.ApplyHighContrastBrushes(resources);

        Assert.IsType<SolidColorBrush>(resources["MoxiFocusRingBrush"]);
        Assert.IsType<SolidColorBrush>(resources["MoxiDividerBrush"]);
        Assert.IsType<SolidColorBrush>(resources["MoxiSuccessBrush"]);
        Assert.IsType<SolidColorBrush>(resources["SettingsToggleOffTrackBrush"]);
        Assert.IsType<SolidColorBrush>(resources["SettingsToggleOffThumbBrush"]);
        Assert.True(((SolidColorBrush)resources["SettingsToggleOffTrackBrush"]!).IsFrozen);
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
}
