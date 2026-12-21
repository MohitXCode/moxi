using Moxi.Core.Media;
using Xunit;

namespace Moxi.UnitTests;

public sealed class MediaProgressCalculatorTests
{
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    private static MediaSessionSnapshot CreateSnapshot(
        MediaPlaybackState state,
        TimeSpan position,
        TimeSpan duration,
        MediaCapabilities? capabilities = null) =>
        new(
            SessionId: "test.player",
            State: state,
            Track: new MediaTrack(
                Title: "Sample Track",
                Artist: "Sample Artist",
                SourceName: "Player",
                ArtworkBytes: null,
                AccentHex: null,
                Duration: duration,
                Position: position,
                PositionUpdatedAtUtc: BaseTime),
            Capabilities: capabilities ?? new MediaCapabilities(true, true, true, true));

    [Fact]
    public void EstimatePosition_AdvancesWhenPlayingAndFreezesWhenPaused()
    {
        var playing = CreateSnapshot(MediaPlaybackState.Playing, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3));
        var paused = CreateSnapshot(MediaPlaybackState.Paused, TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(3));

        Assert.Equal(TimeSpan.FromSeconds(45), MediaProgressCalculator.EstimatePosition(playing, BaseTime.AddSeconds(15)));
        Assert.Equal(TimeSpan.FromSeconds(30), MediaProgressCalculator.EstimatePosition(paused, BaseTime.AddSeconds(15)));
    }

    [Fact]
    public void EstimatePosition_ClampsAtDurationAndHandlesEmptySession()
    {
        var playing = CreateSnapshot(MediaPlaybackState.Playing, TimeSpan.FromSeconds(170), TimeSpan.FromSeconds(180));

        Assert.Equal(TimeSpan.FromSeconds(180), MediaProgressCalculator.EstimatePosition(playing, BaseTime.AddSeconds(30)));
        Assert.Equal(TimeSpan.Zero, MediaProgressCalculator.EstimatePosition(MediaSessionSnapshot.Empty, BaseTime));
    }

    [Fact]
    public void EstimatePosition_HandlesUnknownDurationWithoutClampingToZero()
    {
        var livestream = CreateSnapshot(MediaPlaybackState.Playing, TimeSpan.FromSeconds(42), TimeSpan.Zero);

        Assert.Equal(TimeSpan.FromSeconds(52), MediaProgressCalculator.EstimatePosition(livestream, BaseTime.AddSeconds(10)));
        Assert.Equal(0.0, MediaProgressCalculator.CalculateFraction(TimeSpan.FromSeconds(52), TimeSpan.Zero));
    }

    [Fact]
    public void SeekHelpers_ClampBoundariesCorrectly()
    {
        var duration = TimeSpan.FromMinutes(2);

        Assert.Equal(TimeSpan.Zero, MediaProgressCalculator.ClampSeekTarget(TimeSpan.FromSeconds(-5), duration));
        Assert.Equal(duration, MediaProgressCalculator.ClampSeekTarget(TimeSpan.FromMinutes(5), duration));
        Assert.Equal(TimeSpan.FromSeconds(30), MediaProgressCalculator.FractionToPosition(0.25, duration));
        Assert.Equal(TimeSpan.Zero, MediaProgressCalculator.FractionToPosition(0.5, TimeSpan.Zero));
    }

    [Fact]
    public void FormatTime_FormatsMinutesAndHours()
    {
        Assert.Equal("0:00", MediaProgressCalculator.FormatTime(TimeSpan.FromSeconds(-3)));
        Assert.Equal("1:24", MediaProgressCalculator.FormatTime(TimeSpan.FromSeconds(84)));
        Assert.Equal("1:02:03", MediaProgressCalculator.FormatTime(new TimeSpan(1, 2, 3)));
    }

    [Fact]
    public void EmptySnapshot_ReportsNoActiveSessionAndNoCapabilities()
    {
        Assert.False(MediaSessionSnapshot.Empty.HasActiveSession);
        Assert.False(MediaSessionSnapshot.Empty.Capabilities.CanPlayPause);
        Assert.False(MediaSessionSnapshot.Empty.Capabilities.CanSeek);
        Assert.False(MediaSessionSnapshot.Empty.Capabilities.CanSkipNext);
        Assert.False(MediaSessionSnapshot.Empty.Capabilities.CanSkipPrevious);
    }
}
