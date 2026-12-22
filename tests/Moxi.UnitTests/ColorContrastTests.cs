using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.UnitTests;

public sealed class ColorContrastTests
{
    [Fact]
    public void GetContrastRatio_BlackAndWhite_Is21To1()
    {
        var ratio = ColorContrast.GetContrastRatio((0xFF, 0xFF, 0xFF), (0x00, 0x00, 0x00));
        Assert.InRange(ratio, 20.99, 21.01);
    }

    [Theory]
    [InlineData("#050505", "#8B9CFF", false)]
    [InlineData("#101828", "#66D9B3", false)]
    [InlineData("#1E3A8A", "#6BB8FF", false)]
    [InlineData("#FFFFFF", "#8B9CFF", true)]
    [InlineData("#F5F2EB", "#EAB96A", true)]
    [InlineData("#FACC15", "#FACC15", true)]
    [InlineData("#050505", "#050505", false)]
    [InlineData("#FFFFFF", "#FFFFFF", true)]
    [InlineData("#808080", "#808080", true)]
    public void DeriveNotchPalette_MeetsWcagAaContrastOnRepresentativeOpaqueBackgrounds(
        string bgHex,
        string accentHex,
        bool expectedLightBg)
    {
        Assert.True(AppearanceValidator.TryParseRgb(bgHex, out var br, out var bg, out var bb));
        var background = (br, bg, bb);

        var palette = ColorContrast.DeriveNotchPalette(bgHex, accentHex);

        Assert.Equal(expectedLightBg, palette.IsLightBackground);
        Assert.True(
            ColorContrast.GetContrastRatio(palette.PrimaryText, background) >= ColorContrast.NormalTextAaRatio,
            $"Primary text contrast too low on {bgHex}");
        Assert.True(
            ColorContrast.GetContrastRatio(palette.SecondaryText, background) >= ColorContrast.NormalTextAaRatio,
            $"Secondary text contrast too low on {bgHex}");
        Assert.True(
            ColorContrast.GetContrastRatio(palette.MutedText, background) >= ColorContrast.NormalTextAaRatio,
            $"Muted text contrast too low on {bgHex}");
        Assert.True(
            ColorContrast.GetContrastRatio(palette.AccentOnSurface, background) >= ColorContrast.LargeTextOrUiAaRatio,
            $"Accent contrast too low for {accentHex} on {bgHex}");
    }
}
