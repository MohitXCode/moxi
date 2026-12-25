using Moxi.Core.Configuration;
using Moxi.Core.Notch;
using Moxi.Core.Widgets;
using Xunit;

namespace Moxi.UnitTests;

public sealed class CollapsedPresentationPolicyTests
{
    [Fact]
    public void AppearanceSettings_ShowCollapsedMediaTitle_DefaultsToFalseForPrivacy()
    {
        var defaults = new AppearanceSettings();
        Assert.False(defaults.ShowCollapsedMediaTitle);

        var normalized = AppearanceValidator.Normalize(defaults with { ShowCollapsedMediaTitle = true });
        Assert.True(normalized.ShowCollapsedMediaTitle);
    }

    [Fact]
    public void Resolve_IdleState_UsesBaseWidthAndShowsClock()
    {
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: 164,
            MaxDisplayWidth: 268,
            HasActiveMedia: false,
            IsMediaPlaying: false,
            ShowMediaTitle: false,
            MediaTitle: null,
            HasActiveTimer: false,
            IsTimerRunning: false,
            IsTimerBreak: false));

        Assert.Equal(CollapsedActivityKind.Idle, spec.ActivityKind);
        Assert.Equal(164, spec.TargetWidth);
        Assert.True(spec.ShowClock);
        Assert.False(spec.ShowMediaArtwork);
        Assert.False(spec.ShowMediaTitle);
        Assert.Equal(string.Empty, spec.SafeMediaTitle);
        Assert.False(spec.ShowTimer);
    }

    [Theory]
    [InlineData(false, 164, false, true)]
    [InlineData(true, 244, true, false)]
    public void Resolve_MediaPlaying_RespectsPrivacySettingAndAdaptiveWidth(
        bool showTitle, double expectedWidth, bool expectedTitleVisible, bool expectedClockVisible)
    {
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: 164,
            MaxDisplayWidth: 268,
            HasActiveMedia: true,
            IsMediaPlaying: true,
            ShowMediaTitle: showTitle,
            MediaTitle: "Midnight Horizon — 東京夜景 🎧",
            HasActiveTimer: false,
            IsTimerRunning: false,
            IsTimerBreak: false));

        Assert.Equal(CollapsedActivityKind.MediaPlaying, spec.ActivityKind);
        Assert.Equal(expectedWidth, spec.TargetWidth);
        Assert.True(spec.ShowMediaArtwork);
        Assert.Equal(expectedTitleVisible, spec.ShowMediaTitle);
        Assert.Equal(expectedClockVisible, spec.ShowClock);
        Assert.True(spec.ShowPlaybackBars);
        Assert.False(spec.ShowMediaPausedGlyph);
        if (!showTitle)
        {
            Assert.Equal(string.Empty, spec.SafeMediaTitle);
        }
    }

    [Fact]
    public void Resolve_PausedMedia_StopsPlaybackBarsAndShowsPauseGlyph()
    {
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: 164,
            MaxDisplayWidth: 268,
            HasActiveMedia: true,
            IsMediaPlaying: false,
            ShowMediaTitle: true,
            MediaTitle: "Quiet Drift",
            HasActiveTimer: false,
            IsTimerRunning: false,
            IsTimerBreak: false));

        Assert.Equal(CollapsedActivityKind.MediaPaused, spec.ActivityKind);
        Assert.False(spec.ShowPlaybackBars);
        Assert.True(spec.ShowMediaPausedGlyph);
    }

    [Theory]
    [InlineData(true, false, CollapsedActivityKind.TimerRunning, "FOCUS")]
    [InlineData(true, true, CollapsedActivityKind.TimerRunning, "BREAK")]
    [InlineData(false, false, CollapsedActivityKind.TimerPaused, "PAUSED")]
    public void Resolve_TimerOnly_UsesStableWidthAndSessionLabel(
        bool running, bool isBreak, CollapsedActivityKind expectedKind, string expectedLabel)
    {
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: 164,
            MaxDisplayWidth: 268,
            HasActiveMedia: false,
            IsMediaPlaying: false,
            ShowMediaTitle: false,
            MediaTitle: null,
            HasActiveTimer: true,
            IsTimerRunning: running,
            IsTimerBreak: isBreak));

        Assert.Equal(expectedKind, spec.ActivityKind);
        Assert.Equal(CollapsedPresentationPolicy.TimerOnlyMinWidth, spec.TargetWidth);
        Assert.True(spec.ShowTimer);
        Assert.Equal(expectedLabel, spec.TimerStatusLabel);
    }

    [Theory]
    [InlineData(false, 196)]
    [InlineData(true, 268)]
    public void Resolve_CombinedMediaAndTimer_UsesStableDualWidthAndClampsToNarrowDisplay(
        bool showTitle, double expectedUnclamped)
    {
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: 164,
            MaxDisplayWidth: 268,
            HasActiveMedia: true,
            IsMediaPlaying: true,
            ShowMediaTitle: showTitle,
            MediaTitle: "A Very Long Track Title With Emoji 🎵",
            HasActiveTimer: true,
            IsTimerRunning: true,
            IsTimerBreak: false));

        Assert.Equal(CollapsedActivityKind.CombinedPlaying, spec.ActivityKind);
        Assert.Equal(expectedUnclamped, spec.TargetWidth);
        Assert.True(spec.ShowMediaArtwork);
        Assert.True(spec.ShowTimer);

        var narrow = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: 164,
            MaxDisplayWidth: 180,
            HasActiveMedia: true,
            IsMediaPlaying: true,
            ShowMediaTitle: true,
            MediaTitle: "Track",
            HasActiveTimer: true,
            IsTimerRunning: true,
            IsTimerBreak: false));
        Assert.Equal(180, narrow.TargetWidth);
    }

    [Fact]
    public void HomePresentationPolicy_RespectsHiddenWidgetPreferences()
    {
        var defaultLayout = new WidgetLayoutSettings();
        var dual = HomePresentationPolicy.Resolve(hasActiveMedia: true, hasActiveTimer: true, defaultLayout);
        Assert.Equal(HomeContextMode.Dual, dual.Mode);
        Assert.True(dual.CanOpenMediaWidget);
        Assert.True(dual.CanOpenTimerWidget);

        var (_, hiddenMedia) = WidgetNavigationPolicy.TryMoveToPlacement(
            defaultLayout,
            WidgetLayoutSettings.MediaWidgetId,
            WidgetPlacement.Hidden);
        var timerOnly = HomePresentationPolicy.Resolve(hasActiveMedia: true, hasActiveTimer: true, hiddenMedia);
        Assert.Equal(HomeContextMode.TimerOnly, timerOnly.Mode);
        Assert.False(timerOnly.ShowMediaCard);
        Assert.False(timerOnly.CanOpenMediaWidget);
        Assert.True(timerOnly.ShowTimerCard);
    }

    [Fact]
    public void NotchTransitionCoordinator_AdaptiveCollapsedResize_KeepsExpandedLayerHidden()
    {
        var clock = new FakeClock();
        var coordinator = new Moxi.Core.Motion.NotchTransitionCoordinator(
            164, 34, 16, clock);

        var needsLoop = coordinator.BeginTransition(
            targetWidth: 244,
            targetHeight: 34,
            targetRadius: 16,
            expanding: false,
            mode: Moxi.Core.Motion.MotionMode.Full,
            fullSpanWidth: 266,
            fullSpanHeight: 236,
            isTabResizeOnly: true);

        Assert.True(needsLoop);
        clock.AdvanceSeconds(0.05);
        var step = coordinator.Step();

        Assert.Equal(1.0, step.CollapsedOpacity);
        Assert.Equal(0.0, step.ExpandedOpacity);
        Assert.False(step.IsExpandedLayerVisible);
    }

    private sealed class FakeClock : Moxi.Core.Motion.IMonotonicClock
    {
        private double _seconds;
        public void AdvanceSeconds(double seconds) => _seconds += seconds;
        public double GetTimestampSeconds() => _seconds;
    }
}
