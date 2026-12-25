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
    [InlineData("#2030FF", "#2030FF")]
    [InlineData("#203060", "#585860")]
    [InlineData("#7A97FF", "#7A97FF")]
    [InlineData(" #4361EE ", "#4361EE")]
    public void ResolveSafeAccentHex_EnforcesContrastAndValidFallbacks(string? input, string expected)
    {
        Assert.Equal(expected, MediaAccentPolicy.ResolveSafeAccentHex(input));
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
