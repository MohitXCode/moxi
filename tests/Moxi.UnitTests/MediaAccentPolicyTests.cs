using Moxi.Core.Media;
using Xunit;

namespace Moxi.UnitTests;

public sealed class MediaAccentPolicyTests
{
    [Theory]
    [InlineData(null, MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("", MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("not-a-color", MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("#050505", MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("#FAFAFA", MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("#808080", MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("#10FF0000", MediaAccentPolicy.DefaultAccentHex)]
    [InlineData("#2030FF", "#3245FF")]
    [InlineData("#203060", "#4D64B0")]
    [InlineData("#7A97FF", "#7A97FF")]
    [InlineData(" #4361EE ", "#4361EE")]
    public void ResolveSafeAccentHex_EnforcesContrastAndValidFallbacks(string? input, string expected)
    {
        Assert.Equal(expected, MediaAccentPolicy.ResolveSafeAccentHex(input));
    }

    [Theory]
    [InlineData("#000000", "#12141A")]
    [InlineData("#FFFFFF", "#12141A")]
    [InlineData("#000080", "#12141A")]
    [InlineData("#0000FF", "#12141A")]
    [InlineData("#FF0000", "#12141A")]
    [InlineData("#00FF00", "#12141A")]
    [InlineData("#777777", "#12141A")]
    [InlineData("#7A97FF", "#12141A")]
    [InlineData("#4361EE", "#12141A")]
    [InlineData("#0D1018", "#07080A")]
    [InlineData("#7A97FF", "#F5F6FA")]
    [InlineData("#FAFAFA", "#F5F6FA")]
    [InlineData("#10FF0000", "#181B23")]
    [InlineData("invalid", "#07080A")]
    public void ResolveSafeAccentHex_AlwaysMeetsMinimumUiContrastOnDarkAndLightSurfaces(string candidate, string surface)
    {
        var resolved = MediaAccentPolicy.ResolveSafeAccentHex(candidate, surface);
        Assert.True(Moxi.Core.Configuration.AppearanceValidator.TryParseRgb(resolved, out var r, out var g, out var b));
        Assert.True(Moxi.Core.Configuration.AppearanceValidator.TryParseRgb(surface, out var br, out var bg, out var bb));
        var ratio = Moxi.Core.Configuration.ColorContrast.GetContrastRatio((r, g, b), (br, bg, bb));
        Assert.True(ratio >= Moxi.Core.Configuration.ColorContrast.LargeTextOrUiAaRatio,
            $"Expected >= 3.0 contrast for {candidate} -> {resolved} on {surface}, got {ratio:F2}");
    }

    [Theory]
    [InlineData(null, "Untitled track")]
    [InlineData("   ", "Untitled track")]
    [InlineData("  夜に駆ける — YOASOBI  ", "夜に駆ける — YOASOBI")]
    [InlineData("أغنية جميلة", "أغنية جميلة")]
    public void NormalizeTitle_HandlesMissingAndMultilingualMetadata(string? raw, string expected)
    {
        Assert.Equal(expected, MediaAccentPolicy.NormalizeTitle(raw));
    }

    [Theory]
    [InlineData(null, "Unknown artist")]
    [InlineData("", "Unknown artist")]
    [InlineData(" Atelier Echo ", "Atelier Echo")]
    public void NormalizeArtist_HandlesMissingMetadata(string? raw, string expected)
    {
        Assert.Equal(expected, MediaAccentPolicy.NormalizeArtist(raw));
    }

    [Theory]
    [InlineData(-5, 180, 0.0)]
    [InlineData(90, 180, 0.5)]
    [InlineData(240, 180, 1.0)]
    [InlineData(30, 0, 0.0)]
    public void MediaProgressCalculator_NormalizesEdgeCases(int posSec, int durSec, double expectedFraction)
    {
        var track = new MediaTrack("T", "A", "Spotify", null, null,
            TimeSpan.FromSeconds(durSec), TimeSpan.FromSeconds(posSec), DateTimeOffset.UtcNow);
        var snap = new MediaSessionSnapshot("s1", MediaPlaybackState.Paused, track, MediaCapabilities.None);
        var est = MediaProgressCalculator.EstimatePosition(snap, DateTimeOffset.UtcNow);
        var frac = MediaProgressCalculator.CalculateFraction(est, track.Duration);
        Assert.Equal(expectedFraction, frac, 3);
    }

    [Fact]
    public void MediaProgressCalculator_FormatsLongDurations()
    {
        Assert.Equal("0:00", MediaProgressCalculator.FormatTime(TimeSpan.FromSeconds(-3)));
        Assert.Equal("3:42", MediaProgressCalculator.FormatTime(TimeSpan.FromSeconds(222)));
        Assert.Equal("1:24:17", MediaProgressCalculator.FormatTime(new TimeSpan(1, 24, 17)));
    }
}
