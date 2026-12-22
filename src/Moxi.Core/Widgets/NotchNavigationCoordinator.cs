namespace Moxi.Core.Widgets;

/// <summary>
/// Tracks per-expansion navigation session state so default widget resolution and automatic
/// media switching respect deliberate user actions, direct pinning, and animation reversals
/// without scattering flags across MainWindow.
/// </summary>
public sealed class NotchNavigationCoordinator
{
    public bool HasActiveSession { get; private set; }

    public bool UserManuallySelectedInSession { get; private set; }

    /// <summary>
    /// Ensures an active expanded/pinned session exists. Returns a resolved default widget ID only
    /// when starting a genuine new session; returns <see langword="null"/> when resuming/pinning
    /// an already active interaction (e.g., animation reversal or Expanding → Pinned).
    /// </summary>
    public string? EnsureExpandedSession(WidgetLayoutSettings layout, bool hasActiveMedia)
    {
        if (HasActiveSession)
        {
            return null;
        }

        HasActiveSession = true;
        UserManuallySelectedInSession = false;
        return WidgetNavigationPolicy.ResolveDefaultWidgetId(layout, hasActiveMedia);
    }

    /// <summary>
    /// Starts a fresh session unconditionally (useful for direct session-start tests).
    /// </summary>
    public string BeginExpandedSession(WidgetLayoutSettings layout, bool hasActiveMedia)
    {
        HasActiveSession = true;
        UserManuallySelectedInSession = false;
        return WidgetNavigationPolicy.ResolveDefaultWidgetId(layout, hasActiveMedia);
    }

    public void EndExpandedSession()
    {
        HasActiveSession = false;
        UserManuallySelectedInSession = false;
    }

    /// <summary>
    /// Records an explicit user widget selection (including returning to Home) for the active session.
    /// </summary>
    public void RecordManualSelection() => UserManuallySelectedInSession = true;

    public bool ShouldAutoSwitchToMedia(
        WidgetLayoutSettings layout,
        bool hasActiveMedia,
        string activeWidgetId,
        bool isDraggingOrFocused) =>
        WidgetNavigationPolicy.CanAutoSwitchToMedia(
            layout,
            hasActiveMedia,
            activeWidgetId,
            UserManuallySelectedInSession,
            isDraggingOrFocused);

    public static bool CanAcceptFileDrop(WidgetLayoutSettings layout) =>
        WidgetLayoutValidator.GetPlacement(layout, WidgetLayoutSettings.ShelfWidgetId) != WidgetPlacement.Hidden;

    public static string RevalidateRestoredWidget(WidgetLayoutSettings layout, string previousWidgetId) =>
        WidgetNavigationPolicy.ResolveFallbackWhenHidden(layout, previousWidgetId);
}
