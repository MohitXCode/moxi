using Moxi.Core.Configuration;
using Moxi.Core.Notch;
using Xunit;

namespace Moxi.UnitTests;

public sealed class NotchGeometrySpecTests
{
    [Fact]
    public void CalculateSignatureGeometry_DefaultCollapsed_IsSymmetricalWithExpectedBounds()
    {
        var m = NotchGeometrySpec.CalculateSignatureGeometry(
            NotchGeometrySpec.DefaultCollapsedWidth,
            NotchGeometrySpec.DefaultCollapsedHeight,
            NotchGeometrySpec.DefaultCollapsedRadius);

        Assert.Equal(164.0, m.BodyWidth);
        Assert.Equal(34.0, m.Height);
        Assert.Equal(16.0, m.CornerRadius);
        Assert.Equal(16.0, m.ShoulderWidth);
        Assert.Equal(196.0, m.TotalWidth);

        // Horizontal tangents at y=0, vertical tangents at notch wall x=s and x=totalWidth-s
        Assert.Equal(0.0, m.RightShoulderP1.Y);
        Assert.Equal(0.0, m.LeftShoulderP2.Y);
        Assert.Equal(0.0, m.LeftShoulderEnd.X);
        Assert.Equal(0.0, m.LeftShoulderEnd.Y);
        Assert.Equal(m.TotalWidth - m.ShoulderWidth, m.RightShoulderP2.X);
        Assert.Equal(m.TotalWidth - m.ShoulderWidth, m.RightShoulderEnd.X);
        Assert.Equal(m.ShoulderWidth, m.LeftShoulderP1.X);
        Assert.Equal(m.RightShoulderEnd.Y, m.ShoulderWidth);

        // Exact horizontal mirror symmetry around TotalWidth / 2
        Assert.Equal(m.TotalWidth, m.RightShoulderP1.X + m.LeftShoulderP2.X, precision: 6);
        Assert.Equal(m.TotalWidth, m.RightShoulderP2.X + m.LeftShoulderP1.X, precision: 6);
    }

    [Fact]
    public void CalculateSignatureGeometry_DefaultExpanded_Uses24DipRadiusAnd16DipShoulder()
    {
        var m = NotchGeometrySpec.CalculateSignatureGeometry(
            NotchGeometrySpec.DefaultExpandedWidth,
            NotchGeometrySpec.DefaultExpandedHeight,
            NotchGeometrySpec.DefaultExpandedRadius);

        Assert.Equal(380.0, m.BodyWidth);
        Assert.Equal(224.0, m.Height);
        Assert.Equal(24.0, m.CornerRadius);
        Assert.Equal(16.0, m.ShoulderWidth);
        Assert.Equal(412.0, m.TotalWidth);
    }

    [Theory]
    [InlineData(40, 20, 50, 8.0)]
    [InlineData(200, 34, 30, 18.0)]
    [InlineData(380, 224, 2, 4.0)]
    public void CalculateSignatureGeometry_ClampsRadiusAndMinimumDimensionsSafely(
        double bodyWidth,
        double height,
        double requestedRadius,
        double expectedClampedRadius)
    {
        var m = NotchGeometrySpec.CalculateSignatureGeometry(bodyWidth, height, requestedRadius);
        Assert.Equal(expectedClampedRadius, m.CornerRadius);
        Assert.True(m.TotalWidth > m.BodyWidth);
        Assert.True(m.Height >= m.ShoulderWidth + 8.0);
    }

    [Theory]
    [InlineData(164, false, false, 164)]
    [InlineData(164, true, false, 244)]
    [InlineData(164, false, true, 176)]
    [InlineData(164, true, true, 268)]
    [InlineData(250, true, false, 250)]
    [InlineData(164, true, true, 220, 220)]
    [InlineData(136, false, false, 136)]
    [InlineData(260, false, false, 260)]
    [InlineData(164, false, false, 100, 100)]
    [InlineData(164, true, false, 244, double.NaN)]
    public void ComputeAdaptiveCollapsedWidth_RespectsBoundsAndActivity(
        int idleWidth,
        bool hasMedia,
        bool hasTimer,
        double expected,
        double maxAllowed = 268)
    {
        var actual = NotchGeometrySpec.ComputeAdaptiveCollapsedWidth(idleWidth, hasMedia, hasTimer, maxAllowed);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NotchGeometrySpec_MatchesAppearanceSettingsDefaults()
    {
        Assert.Equal(AppearanceSettings.DefaultCollapsedWidth, NotchGeometrySpec.DefaultCollapsedWidth);
        Assert.Equal(AppearanceSettings.DefaultCollapsedHeight, NotchGeometrySpec.DefaultCollapsedHeight);
        Assert.Equal(AppearanceSettings.DefaultCollapsedCornerRadius, NotchGeometrySpec.DefaultCollapsedRadius);
        Assert.Equal(AppearanceSettings.DefaultExpandedCornerRadius, NotchGeometrySpec.DefaultExpandedRadius);
    }

    [Fact]
    public void ColorContrast_HybridDNotchPalette_MeetsWcagNormalTextAa()
    {
        var palette = ColorContrast.DeriveNotchPalette(
            AppearanceSettings.DefaultBackgroundHex,
            AppearanceSettings.DefaultAccentHex);

        Assert.False(palette.IsLightBackground);
        var bg = (R: (byte)0x07, G: (byte)0x08, B: (byte)0x0A);
        var card = palette.SecondarySurface;

        Assert.True(ColorContrast.GetContrastRatio(palette.PrimaryText, bg) >= 4.5);
        Assert.True(ColorContrast.GetContrastRatio(palette.SecondaryText, bg) >= 4.5);
        Assert.True(ColorContrast.GetContrastRatio(palette.MutedText, bg) >= 4.5);
        Assert.True(ColorContrast.GetContrastRatio(palette.MutedText, card) >= 4.5);
        Assert.True(ColorContrast.GetContrastRatio(palette.AccentOnSurface, bg) >= 3.0);
        Assert.True(ColorContrast.GetContrastRatio(palette.AccentOnSurface, card) >= 3.0);
    }
}
