using Moxi.Core.Widgets;
using Xunit;

namespace Moxi.UnitTests;

public sealed class NotchNavigationCoordinatorTests
{
    [Fact]
    public void BeginExpandedSession_ResolvesDefaultAndResetsManualSelection()
    {
        var coordinator = new NotchNavigationCoordinator();
        var layout = new WidgetLayoutSettings { DefaultWidgetId = WidgetLayoutSettings.CalendarWidgetId };

        Assert.Equal(WidgetLayoutSettings.CalendarWidgetId, coordinator.BeginExpandedSession(layout, hasActiveMedia: true));
        Assert.False(coordinator.UserManuallySelectedInSession);

        coordinator.RecordManualSelection();
        Assert.True(coordinator.UserManuallySelectedInSession);
        Assert.False(coordinator.ShouldAutoSwitchToMedia(layout, hasActiveMedia: true, WidgetLayoutSettings.HomeWidgetId, isDraggingOrFocused: false));

        // New expanded session resets manual override flag.
        Assert.Equal(WidgetLayoutSettings.CalendarWidgetId, coordinator.BeginExpandedSession(layout, hasActiveMedia: true));
        Assert.False(coordinator.UserManuallySelectedInSession);
    }

    [Fact]
    public void BeginExpandedSession_AutomaticMode_FollowsAutoShowActiveMedia()
    {
        var coordinator = new NotchNavigationCoordinator();
        var layoutOn = new WidgetLayoutSettings { AutoShowActiveMedia = true };
        var layoutOff = new WidgetLayoutSettings { AutoShowActiveMedia = false };

        Assert.Equal(WidgetLayoutSettings.MediaWidgetId, coordinator.BeginExpandedSession(layoutOn, hasActiveMedia: true));
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, coordinator.BeginExpandedSession(layoutOn, hasActiveMedia: false));
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, coordinator.BeginExpandedSession(layoutOff, hasActiveMedia: true));
    }

    [Fact]
    public void CanAcceptFileDrop_RejectsWhenShelfHidden()
    {
        var visibleLayout = new WidgetLayoutSettings();
        Assert.True(NotchNavigationCoordinator.CanAcceptFileDrop(visibleLayout));

        var (_, hiddenShelf) = WidgetNavigationPolicy.TryMoveToPlacement(
            visibleLayout, WidgetLayoutSettings.ShelfWidgetId, WidgetPlacement.Hidden);
        Assert.False(NotchNavigationCoordinator.CanAcceptFileDrop(hiddenShelf));
    }

    [Fact]
    public void ShouldAutoSwitchToMedia_RespectsManualHomeAndDragging()
    {
        var coordinator = new NotchNavigationCoordinator();
        var layout = new WidgetLayoutSettings { AutoShowActiveMedia = true };

        Assert.True(coordinator.ShouldAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, isDraggingOrFocused: false));
        Assert.False(coordinator.ShouldAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, isDraggingOrFocused: true));

        coordinator.RecordManualSelection();
        Assert.False(coordinator.ShouldAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, isDraggingOrFocused: false));

        coordinator.EndExpandedSession();
        Assert.True(coordinator.ShouldAutoSwitchToMedia(layout, true, WidgetLayoutSettings.HomeWidgetId, isDraggingOrFocused: false));
    }

    [Fact]
    public void TryMoveToPlacement_SameGroupDownwardAndUpward_PreservesExactOrder()
    {
        var layout = new WidgetLayoutSettings();
        // Default Primary: Home(0), Media(1), Notes(2), Timer(3)
        var (downOutcome, afterDown) = WidgetNavigationPolicy.TryMoveToPlacement(
            layout, WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.Primary, targetIndex: 3);
        Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, downOutcome);

        var primaryAfterDown = WidgetLayoutValidator.GetGroup(afterDown, WidgetPlacement.Primary);
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, primaryAfterDown[0].WidgetId);
        Assert.Equal(WidgetLayoutSettings.NotesWidgetId, primaryAfterDown[1].WidgetId);
        Assert.Equal(WidgetLayoutSettings.TimerWidgetId, primaryAfterDown[2].WidgetId);
        Assert.Equal(WidgetLayoutSettings.MediaWidgetId, primaryAfterDown[3].WidgetId);

        // Move back up to index 1.
        var (upOutcome, afterUp) = WidgetNavigationPolicy.TryMoveToPlacement(
            afterDown, WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.Primary, targetIndex: 1);
        Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, upOutcome);
        var primaryAfterUp = WidgetLayoutValidator.GetGroup(afterUp, WidgetPlacement.Primary);
        Assert.Equal(WidgetLayoutSettings.MediaWidgetId, primaryAfterUp[1].WidgetId);
    }

    [Fact]
    public void EnsureExpandedSession_DoesNotResetOnAnimationReversalOrPin()
    {
        var coordinator = new NotchNavigationCoordinator();
        var layout = new WidgetLayoutSettings { DefaultWidgetId = WidgetLayoutSettings.CalendarWidgetId };

        Assert.Equal(WidgetLayoutSettings.CalendarWidgetId, coordinator.EnsureExpandedSession(layout, hasActiveMedia: true));
        coordinator.RecordManualSelection();

        // Direct pin or reversing incomplete collapse keeps existing session & manual selection.
        Assert.Null(coordinator.EnsureExpandedSession(layout, hasActiveMedia: true));
        Assert.True(coordinator.UserManuallySelectedInSession);

        // Full collapse ends the session so next expansion resolves the default again.
        coordinator.EndExpandedSession();
        Assert.Equal(WidgetLayoutSettings.CalendarWidgetId, coordinator.EnsureExpandedSession(layout, hasActiveMedia: true));
        Assert.False(coordinator.UserManuallySelectedInSession);
    }

    [Fact]
    public void RevalidateRestoredWidget_FallsBackToHomeWhenHidden()
    {
        var (_, hiddenCalendar) = WidgetNavigationPolicy.TryMoveToPlacement(
            new WidgetLayoutSettings(), WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Hidden);

        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, NotchNavigationCoordinator.RevalidateRestoredWidget(hiddenCalendar, WidgetLayoutSettings.CalendarWidgetId));
        Assert.Equal(WidgetLayoutSettings.NotesWidgetId, NotchNavigationCoordinator.RevalidateRestoredWidget(hiddenCalendar, WidgetLayoutSettings.NotesWidgetId));
    }

    [Theory]
    // Same-group Primary [Home(0), Media(1), Notes(2), Timer(3)]
    [InlineData(1, 2, true, true, true, false, 4, 2)]   // Drag Media(1) after Notes(2) -> index 2 (Home, Notes, Media, Timer)
    [InlineData(1, 2, false, true, true, false, 4, 1)]  // Drag Media(1) before Notes(2) -> index 1 (no-op)
    [InlineData(1, 3, true, true, true, false, 4, 3)]   // Drag Media(1) after Timer(3) -> index 3 (Home, Notes, Timer, Media)
    [InlineData(1, 3, false, true, true, false, 4, 2)]  // Drag Media(1) before Timer(3) -> index 2 (Home, Notes, Media, Timer)
    [InlineData(3, 1, false, true, true, false, 4, 1)]  // Drag Timer(3) before Media(1) -> index 1 (Home, Timer, Media, Notes)
    [InlineData(3, 1, true, true, true, false, 4, 2)]   // Drag Timer(3) after Media(1) -> index 2 (Home, Media, Timer, Notes)
    [InlineData(2, 0, false, true, true, false, 4, 1)]  // Cannot drop before Home -> clamped to index 1
    // Cross-group into More [Clipboard(0), Shelf(1), Calendar(2), Monitor(3)]
    [InlineData(-1, 0, false, false, false, false, 4, 0)] // Before first row in More
    [InlineData(-1, 3, true, false, false, false, 4, 4)]  // After last row in More
    [InlineData(-1, 1, true, false, false, false, 4, 2)]  // After Shelf in More
    public void ResolveDropInsertionIndex_HandlesSameGroupAndCrossGroupAccurately(
        int sourceIndex,
        int targetIndex,
        bool insertAfter,
        bool sameGroup,
        bool targetIsPrimary,
        bool sourceIsHome,
        int targetGroupCount,
        int expected)
    {
        var actual = WidgetNavigationPolicy.ResolveDropInsertionIndex(
            sourceIndex,
            targetIndex,
            insertAfter,
            sameGroup,
            targetIsPrimary,
            sourceIsHome,
            targetGroupCount);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ResolveDropInsertionIndex_ThenTryMove_ProducesExactExpectedOrder()
    {
        // Exact repro from PR review:
        // Original: Home(0), Media(1), Notes(2), Timer(3)
        // Drag Media immediately below Notes -> Home, Notes, Media, Timer
        var layout = new WidgetLayoutSettings();
        var idx = WidgetNavigationPolicy.ResolveDropInsertionIndex(
            sourceIndex: 1,
            targetIndex: 2,
            insertAfter: true,
            sameGroup: true,
            targetIsPrimary: true,
            sourceIsHome: false,
            targetGroupCount: 4);

        var (outcome, updated) = WidgetNavigationPolicy.TryMoveToPlacement(
            layout, WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.Primary, idx);

        Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, outcome);
        var primary = WidgetLayoutValidator.GetGroup(updated, WidgetPlacement.Primary);
        Assert.Equal(WidgetLayoutSettings.HomeWidgetId, primary[0].WidgetId);
        Assert.Equal(WidgetLayoutSettings.NotesWidgetId, primary[1].WidgetId);
        Assert.Equal(WidgetLayoutSettings.MediaWidgetId, primary[2].WidgetId);
        Assert.Equal(WidgetLayoutSettings.TimerWidgetId, primary[3].WidgetId);
    }
}
