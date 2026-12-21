using System.Media;
using Moxi.Core.Timer;

namespace Moxi.Platform.Windows.Timer;

/// <summary>
/// Delivers optional non-blocking Windows completion notifications and system sounds
/// without changing system volume, interrupting media, or stealing keyboard focus.
/// </summary>
public sealed class TimerNotificationService
{
    private readonly TrayIconService _trayIconService;

    public TimerNotificationService(TrayIconService trayIconService)
    {
        _trayIconService = trayIconService;
    }

    public void NotifyPhaseCompleted(FocusCompletionEvent completion, FocusTimerOptions options)
    {
        ArgumentNullException.ThrowIfNull(completion);
        ArgumentNullException.ThrowIfNull(options);

        var (title, body) = completion.CompletedPhase switch
        {
            FocusPhase.Focus => (
                "Focus session complete",
                completion.NextPhase == FocusPhase.LongBreak
                    ? $"Completed {completion.DurationMinutes}m of focus. Time for a long break."
                    : $"Completed {completion.DurationMinutes}m of focus. Take a short break."),
            FocusPhase.ShortBreak => ("Short break complete", "Ready to start your next focus session."),
            FocusPhase.LongBreak => ("Long break complete", "Ready to begin a fresh Pomodoro cycle."),
            _ => ("Timer complete", "Session finished."),
        };

        if (options.NotificationsEnabled)
        {
            _trayIconService.ShowNotification(title, body);
        }

        if (options.SoundEnabled)
        {
            try
            {
                SystemSounds.Asterisk.Play();
            }
            catch (InvalidOperationException)
            {
                // Audio device unavailable; ignore gracefully.
            }
        }
    }
}
