using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.UnitTests;

public sealed class AppearanceValidatorTests
{
    [Fact]
    public void Normalize_NullInput_ReturnsDefaults()
    {
        var result = AppearanceValidator.Normalize(null);

        Assert.Equal(AppearanceSettings.DefaultAccentHex, result.AccentColorHex);
        Assert.Equal(AppearanceSettings.DefaultBackgroundHex, result.NotchBackgroundHex);
        Assert.Equal(AppearanceSettings.DefaultBackgroundOpacity, result.NotchBackgroundOpacity);
        Assert.Equal(AppearanceSettings.DefaultCollapsedWidth, result.CollapsedWidth);
        Assert.Equal(AppearanceSettings.DefaultCollapsedHeight, result.CollapsedHeight);
        Assert.Equal(AppearanceSettings.DefaultCollapsedCornerRadius, result.CollapsedCornerRadius);
        Assert.Equal(AppearanceSettings.DefaultExpandedCornerRadius, result.ExpandedCornerRadius);
        Assert.Equal(AppearanceSettings.DefaultMotionMode, result.MotionMode);
    }

    [Theory]
    [InlineData("#8b9cff", "#8B9CFF")]
    [InlineData("66d9b3", "#66D9B3")]
    [InlineData("  #050505  ", "#050505")]
    [InlineData("ABCDEF", "#ABCDEF")]
    public void TryNormalizeHex_ValidInputs_CanonicalizesUppercase(string input, string expected)
    {
        Assert.True(AppearanceValidator.TryNormalizeHex(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("#FFF")]
    [InlineData("#12345")]
    [InlineData("#1234567")]
    [InlineData("#ZZZZZZ")]
    [InlineData("not-a-color")]
    public void TryNormalizeHex_InvalidInputs_ReturnsFalse(string? input)
    {
        Assert.False(AppearanceValidator.TryNormalizeHex(input, out _));
    }

    [Fact]
    public void TryParseRgb_ValidAndInvalid()
    {
        Assert.True(AppearanceValidator.TryParseRgb("#8B9CFF", out var r, out var g, out var b));
        Assert.Equal(0x8B, r);
        Assert.Equal(0x9C, g);
        Assert.Equal(0xFF, b);

        Assert.False(AppearanceValidator.TryParseRgb("bad", out _, out _, out _));
    }

    [Fact]
    public void Normalize_ClampsGeometryAndOpacityBounds()
    {
        var input = new AppearanceSettings
        {
            AccentColorHex = "invalid",
            NotchBackgroundHex = "123",
            NotchBackgroundOpacity = 0.1,
            CollapsedWidth = 50,
            CollapsedHeight = 999,
            CollapsedCornerRadius = 1,
            ExpandedCornerRadius = 100,
            MotionMode = "Extreme",
        };

        var result = AppearanceValidator.Normalize(input);

        Assert.Equal(AppearanceSettings.DefaultAccentHex, result.AccentColorHex);
        Assert.Equal(AppearanceSettings.DefaultBackgroundHex, result.NotchBackgroundHex);
        Assert.Equal(AppearanceSettings.MinBackgroundOpacity, result.NotchBackgroundOpacity);
        Assert.Equal(AppearanceSettings.MinCollapsedWidth, result.CollapsedWidth);
        Assert.Equal(AppearanceSettings.MaxCollapsedHeight, result.CollapsedHeight);
        Assert.Equal(AppearanceSettings.MinCollapsedCornerRadius, result.CollapsedCornerRadius);
        Assert.Equal(AppearanceSettings.MaxExpandedCornerRadius, result.ExpandedCornerRadius);
        Assert.Equal(AppearanceSettings.DefaultMotionMode, result.MotionMode);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Normalize_NonFiniteOpacity_FallsBackToDefault(double badOpacity)
    {
        var result = AppearanceValidator.Normalize(new AppearanceSettings { NotchBackgroundOpacity = badOpacity });
        Assert.Equal(AppearanceSettings.DefaultBackgroundOpacity, result.NotchBackgroundOpacity);
    }

    [Theory]
    [InlineData("Subtle", "Subtle")]
    [InlineData("Off", "Off")]
    [InlineData("Default", "Default")]
    [InlineData("Unknown", "Default")]
    [InlineData(null, "Default")]
    public void NormalizeMotionMode_HandlesAllInputs(string? input, string expected)
    {
        Assert.Equal(expected, AppearanceValidator.NormalizeMotionMode(input));
    }

    [Fact]
    public void SettingsValidator_NormalizesAppearanceAndBumpsSchemaVersion()
    {
        var migrated = SettingsValidator.Normalize(new MoxiSettings
        {
            SchemaVersion = 1,
            HoverDelayMs = 250,
            Appearance = new AppearanceSettings { CollapsedWidth = 999 },
        });

        Assert.Equal(MoxiSettings.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Equal(250, migrated.HoverDelayMs);
        Assert.Equal(AppearanceSettings.MaxCollapsedWidth, migrated.Appearance.CollapsedWidth);
    }
}
