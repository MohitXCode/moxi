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
    [InlineData(false, 168)]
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

    [Theory]
    [InlineData(120, false, false, false, false)]
    [InlineData(136, false, false, false, false)]
    [InlineData(164, true, true, true, true)]
    [InlineData(176, true, true, true, true)]
    [InlineData(196, true, true, true, true)]
    [InlineData(220, true, true, true, true)]
    [InlineData(244, true, true, true, true)]
    [InlineData(268, true, true, true, true)]
    public void Resolve_ConstrainedBodyWidths_AppliesPredictableFallbacks(
        double maxWidth,
        bool expectedMediaArt,
        bool expectedTitleWhenEnabled,
        bool expectedCombinedArt,
        bool expectedTimerStatus)
    {
        var mediaOnly = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            164, maxWidth, true, true, true, "Midnight Horizon", false, false, false));
        Assert.True(mediaOnly.TargetWidth <= maxWidth);
        Assert.Equal(expectedMediaArt, mediaOnly.ShowMediaArtwork);
        Assert.Equal(expectedTitleWhenEnabled, mediaOnly.ShowMediaTitle);
        Assert.True(mediaOnly.ShowPlaybackBars);

        var combined = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            164, maxWidth, true, true, false, "Midnight Horizon", true, true, false));
        Assert.True(combined.TargetWidth <= maxWidth);
        Assert.Equal(expectedCombinedArt, combined.ShowMediaArtwork);
        Assert.True(combined.ShowTimer);

        var timerOnly = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            164, maxWidth, false, false, false, null, true, true, false));
        Assert.True(timerOnly.TargetWidth <= maxWidth);
        Assert.True(timerOnly.ShowTimer);
        Assert.Equal(expectedTimerStatus, !string.IsNullOrEmpty(timerOnly.TimerStatusLabel));
    }

    [Theory]
    [InlineData("   ", false, "")]
    [InlineData("", false, "")]
    [InlineData("夜に駆ける — YOASOBI", true, "夜に駆ける — YOASOBI")]
    public void Resolve_WhitespaceEmptyAndUnicodeTitles_HandledSafely(
        string rawTitle, bool showTitle, string expectedSafe)
    {
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            164, 268, true, true, showTitle, rawTitle, false, false, false));
        Assert.Equal(expectedSafe, spec.SafeMediaTitle);
        Assert.Equal(showTitle && expectedSafe.Length > 0, spec.ShowMediaTitle);
    }

    [Fact]
    public void DisplaySelectionPolicy_CalculateAvailableCollapsedBodyWidth_AccountsForDpiAndShoulders()
    {
        // Standard 1920px @ 1.0x monitor -> bounded by host 440 - 32 shoulders = 408
        var standard = new Moxi.Core.Platform.DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0, 0, 0, 1920, 1032);
        Assert.Equal(408.0, Moxi.Core.Behavior.DisplaySelectionPolicy.CalculateAvailableCollapsedBodyWidth(
            standard, 440, 16, Moxi.Core.Behavior.HorizontalNotchPosition.Center, 0));

        // Mixed-DPI narrow monitor: 378 physical px @ 1.5x = 252 DIP -> 252 - 32 shoulders = 220 DIP
        var narrowHiDpi = new Moxi.Core.Platform.DisplayInfo(@"\\.\DISPLAY2", false, 378, 800, 1.5, 1.5, 1920, 0, 1920, 0, 378, 760);
        Assert.Equal(220.0, Moxi.Core.Behavior.DisplaySelectionPolicy.CalculateAvailableCollapsedBodyWidth(
            narrowHiDpi, 440, 16, Moxi.Core.Behavior.HorizontalNotchPosition.Center, 0));

        // Physically impossible dimension (60 DIP -> 60 - 32 = 28) -> clamps cleanly to 40 DIP minimum
        var impossible = new Moxi.Core.Platform.DisplayInfo(@"\\.\DISPLAY3", false, 60, 400, 1.0, 1.0, 0, 0, 0, 0, 60, 400);
        Assert.Equal(40.0, Moxi.Core.Behavior.DisplaySelectionPolicy.CalculateAvailableCollapsedBodyWidth(
            impossible, 440, 16, Moxi.Core.Behavior.HorizontalNotchPosition.Center, 0));
    }

    [Theory]
    [InlineData(152, 1.0, 0, Moxi.Core.Behavior.HorizontalNotchPosition.Center, 0)]
    [InlineData(168, 1.25, -400, Moxi.Core.Behavior.HorizontalNotchPosition.Left, -80)]
    [InlineData(196, 1.5, 0, Moxi.Core.Behavior.HorizontalNotchPosition.Right, 120)]
    [InlineData(228, 1.0, -300, Moxi.Core.Behavior.HorizontalNotchPosition.Center, 400)]
    [InlineData(276, 1.75, 1920, Moxi.Core.Behavior.HorizontalNotchPosition.Left, -400)]
    [InlineData(300, 2.0, -1000, Moxi.Core.Behavior.HorizontalNotchPosition.Right, 0)]
    [InlineData(360, 1.0, 0, Moxi.Core.Behavior.HorizontalNotchPosition.Center, 60)]
    [InlineData(440, 1.5, 0, Moxi.Core.Behavior.HorizontalNotchPosition.Left, 0)]
    [InlineData(480, 1.0, 0, Moxi.Core.Behavior.HorizontalNotchPosition.Right, 0)]
    public void DisplaySelectionPolicy_NarrowAndStandardMonitors_KeepVisibleNotchWithinMonitorBounds(
        double monitorDipWidth,
        double dpiScale,
        double monitorDipLeft,
        Moxi.Core.Behavior.HorizontalNotchPosition position,
        int offsetDip)
    {
        var physWidth = (int)Math.Round(monitorDipWidth * dpiScale);
        var physLeft = (int)Math.Round(monitorDipLeft * dpiScale);
        var monitor = new Moxi.Core.Platform.DisplayInfo(
            @"\\.\DISPLAY2", false, physWidth, 900, dpiScale, dpiScale, physLeft, 0, physLeft, 0, physWidth, 860);

        var bodyCap = Moxi.Core.Behavior.DisplaySelectionPolicy.CalculateAvailableCollapsedBodyWidth(
            monitor, 440, 16, position, offsetDip);
        var spec = CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            164, bodyCap, true, true, true, "Midnight Horizon", false, false, false));
        var visibleTotalWidth = spec.TargetWidth + 32.0;

        var placement = Moxi.Core.Behavior.DisplaySelectionPolicy.CalculatePlacement(
            monitor, 440, 320, position, offsetDip, visibleWidthDip: visibleTotalWidth);
        var hostCenter = placement.Left + (440.0 / 2.0);
        var visibleLeft = hostCenter - (visibleTotalWidth / 2.0);
        var visibleRight = hostCenter + (visibleTotalWidth / 2.0);

        if (visibleTotalWidth <= monitor.DipWidth + 0.01)
        {
            Assert.True(visibleLeft >= monitor.DipLeft - 0.5, $"visibleLeft={visibleLeft} < DipLeft={monitor.DipLeft}");
            Assert.True(visibleRight <= monitor.DipLeft + monitor.DipWidth + 0.5, $"visibleRight={visibleRight} > DipRight={monitor.DipLeft + monitor.DipWidth}");
        }

        var (px, _, pHostW, _) = Moxi.Core.Behavior.DisplaySelectionPolicy.CalculatePhysicalPlacement(
            monitor, 440, 320, position, offsetDip, visibleWidthDip: visibleTotalWidth);
        var pCenter = px + (pHostW / 2.0);
        var pVisHalf = (visibleTotalWidth * dpiScale) / 2.0;
        if (visibleTotalWidth <= monitor.DipWidth + 0.01)
        {
            Assert.True(pCenter - pVisHalf >= monitor.BoundsLeft - 1.5);
            Assert.True(pCenter + pVisHalf <= monitor.BoundsLeft + monitor.Width + 1.5);
        }
    }

    private sealed class FakeClock : Moxi.Core.Motion.IMonotonicClock
    {
        private double _seconds;
        public void AdvanceSeconds(double seconds) => _seconds += seconds;
        public double GetTimestampSeconds() => _seconds;
    }
}
