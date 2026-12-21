using Moxi.Core.Media;
using Xunit;

namespace Moxi.UnitTests;

public sealed class MediaActivityPolicyTests
{
    [Fact]
    public void CollapsedPlayingVisibleAwake_AnimatesBarsOnly()
    {
        Assert.True(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true,
            isSystemSuspended: false,
            isDisplayOn: true,
            hasActiveMedia: true,
            isPlaying: true,
            isExpandedOrExpanding: false,
            reduceMotion: false));

        Assert.False(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: true,
            isSystemSuspended: false,
            isDisplayOn: true,
            hasActiveMedia: true,
            isPlaying: true,
            isExpandedOrExpanding: false));
    }

    [Fact]
    public void ExpandedPlaying_RunsProgressTimerAndStopsBars()
    {
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true,
            isSystemSuspended: false,
            isDisplayOn: true,
            hasActiveMedia: true,
            isPlaying: true,
            isExpandedOrExpanding: true,
            reduceMotion: false));

        Assert.True(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: true,
            isSystemSuspended: false,
            isDisplayOn: true,
            hasActiveMedia: true,
            isPlaying: true,
            isExpandedOrExpanding: true));
    }

    [Fact]
    public void HiddenWindow_StopsAnimationsAndProgressTimer()
    {
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: false, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: false, reduceMotion: false));

        Assert.False(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: false, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: true));
    }

    [Fact]
    public void PausedOrNoMedia_StopsAnimationsAndProgressTimer()
    {
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: false, isExpandedOrExpanding: false, reduceMotion: false));
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: false, isPlaying: true, isExpandedOrExpanding: false, reduceMotion: false));

        Assert.False(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: true, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: false, isExpandedOrExpanding: true));
    }

    [Fact]
    public void ReducedMotion_DisablesDecorativeBarsButKeepsExpandedProgressTimer()
    {
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: false, reduceMotion: true));

        Assert.True(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: true, isSystemSuspended: false, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: true));
    }

    [Fact]
    public void SystemSuspended_StopsAllWorkEvenWhenDisplayReportsOn()
    {
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true, isSystemSuspended: true, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: false, reduceMotion: false));

        Assert.False(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: true, isSystemSuspended: true, isDisplayOn: true,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: true));
    }

    [Fact]
    public void DisplayPowerOff_StopsAllWorkSeparatelyFromSystemSuspension()
    {
        Assert.False(MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: true, isSystemSuspended: false, isDisplayOn: false,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: false, reduceMotion: false));

        Assert.False(MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: true, isSystemSuspended: false, isDisplayOn: false,
            hasActiveMedia: true, isPlaying: true, isExpandedOrExpanding: true));
    }
}
