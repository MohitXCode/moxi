namespace Moxi.Core.Configuration;

/// <summary>
/// User decision when a persistence subsystem fails during application exit.
/// </summary>
public enum ShutdownFailureChoice
{
    Retry,
    Discard,
    Cancel,
}

/// <summary>
/// Coordinates independent Quick Notes and Focus Timer shutdown flushes so discarding one
/// subsystem never skips the other, cancelling resets temporary discard choices, and newer
/// note edits occurring during timer persistence are always rechecked before exit.
/// </summary>
public static class ShutdownCoordinator
{
    public static async Task<bool> RunAsync(
        Func<bool> hasUnsavedNotes,
        Func<Task<bool>> flushNotesAsync,
        Func<ShutdownFailureChoice> promptNotesFailure,
        Func<Task<bool>> flushTimerAsync,
        Func<ShutdownFailureChoice> promptTimerFailure,
        Action cancelTimerShutdown)
    {
        ArgumentNullException.ThrowIfNull(hasUnsavedNotes);
        ArgumentNullException.ThrowIfNull(flushNotesAsync);
        ArgumentNullException.ThrowIfNull(promptNotesFailure);
        ArgumentNullException.ThrowIfNull(flushTimerAsync);
        ArgumentNullException.ThrowIfNull(promptTimerFailure);
        ArgumentNullException.ThrowIfNull(cancelTimerShutdown);

        // Local per-exit flags: automatically reset if exit is cancelled.
        var allowDiscardNotes = false;
        var allowDiscardTimer = false;
        var timerFlushed = false;

        while (true)
        {
            while (!allowDiscardNotes && hasUnsavedNotes())
            {
                if (await flushNotesAsync().ConfigureAwait(true))
                {
                    // Recheck in case a newer edit occurred during the in-flight save.
                    continue;
                }

                switch (promptNotesFailure())
                {
                    case ShutdownFailureChoice.Cancel:
                        if (timerFlushed)
                        {
                            cancelTimerShutdown();
                        }

                        return false;
                    case ShutdownFailureChoice.Discard:
                        allowDiscardNotes = true;
                        break;
                    case ShutdownFailureChoice.Retry:
                        break;
                }
            }

            if (!allowDiscardTimer && !timerFlushed)
            {
                var timerSaved = await flushTimerAsync().ConfigureAwait(true);
                if (timerSaved)
                {
                    timerFlushed = true;
                }
                else
                {
                    switch (promptTimerFailure())
                    {
                        case ShutdownFailureChoice.Cancel:
                            cancelTimerShutdown();
                            return false;
                        case ShutdownFailureChoice.Discard:
                            allowDiscardTimer = true;
                            break;
                        case ShutdownFailureChoice.Retry:
                            continue;
                    }
                }
            }

            // Recheck notes after async timer persistence in case new edits arrived during timer flush.
            if (!allowDiscardNotes && hasUnsavedNotes())
            {
                continue;
            }

            return true;
        }
    }
}
