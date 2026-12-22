namespace Moxi.Core.Widgets;

/// <summary>
/// Tracks per-expansion navigation session state so default widget resolution and automatic
/// media switching respect deliberate user actions without scattering flags across MainWindow.
/// </summary>
public sealed class NotchNavigationCoordinator
{
    public bool UserManuallySelectedInSession { get; private set; }

    /// <summary>
    /// Begins a new expanded interaction session (Collapsed → Expanding/Pinned), resetting manual
    /// override state and resolving the preferred opening widget once for this session.
    /// </summary>
    public string BeginExpandedSession(WidgetLayoutSettings layout, bool hasActiveMedia)
    {
        UserManuallySelectedInSession = false;
        return WidgetNavigationPolicy.ResolveDefaultWidgetId(layout, hasActiveMedia);
    }

    public void EndExpandedSession() => UserManuallySelectedInSession = false;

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
}
