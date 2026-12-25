using Moxi.Core.Widgets;

namespace Moxi.Core.Notch;

/// <summary>
/// Layout mode for the contextual expanded Home view.
/// </summary>
public enum HomeContextMode
{
    Idle = 0,
    MediaOnly = 1,
    TimerOnly = 2,
    Dual = 3,
}

/// <summary>
/// Deterministic presentation model for contextual Home cards and hidden-widget respect.
/// </summary>
public readonly record struct HomePresentationSpec(
    HomeContextMode Mode,
    bool ShowMediaCard,
    bool CanOpenMediaWidget,
    bool ShowTimerCard,
    bool CanOpenTimerWidget);

public static class HomePresentationPolicy
{
    public static HomePresentationSpec Resolve(
        bool hasActiveMedia,
        bool hasActiveTimer,
        WidgetLayoutSettings? widgets)
    {
        var layout = widgets ?? new WidgetLayoutSettings();
        var mediaHidden = layout.Entries.Any(e =>
            string.Equals(e.WidgetId, WidgetLayoutSettings.MediaWidgetId, StringComparison.Ordinal)
            && e.Placement == WidgetPlacement.Hidden);
        var timerHidden = layout.Entries.Any(e =>
            string.Equals(e.WidgetId, WidgetLayoutSettings.TimerWidgetId, StringComparison.Ordinal)
            && e.Placement == WidgetPlacement.Hidden);

        var showMedia = hasActiveMedia && !mediaHidden;
        var showTimer = hasActiveTimer && !timerHidden;

        var mode = (showMedia, showTimer) switch
        {
            (true, true) => HomeContextMode.Dual,
            (true, false) => HomeContextMode.MediaOnly,
            (false, true) => HomeContextMode.TimerOnly,
            _ => HomeContextMode.Idle,
        };

        return new HomePresentationSpec(
            Mode: mode,
            ShowMediaCard: showMedia,
            CanOpenMediaWidget: showMedia && !mediaHidden,
            ShowTimerCard: showTimer,
            CanOpenTimerWidget: showTimer && !timerHidden);
    }
}
