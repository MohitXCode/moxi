namespace Moxi.Core.Configuration;

/// <summary>
/// Outcome of discarding/reconciling provisional OS or settings changes.
/// </summary>
public sealed record SettingsReconciliationResult(bool Succeeded, string? ErrorMessage = null)
{
    public static readonly SettingsReconciliationResult Ok = new(true);

    public static SettingsReconciliationResult Fail(string message) => new(false, message);
}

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
/// Coordinates independent Quick Notes, Focus Timer, and Settings shutdown flushes so discarding one
/// subsystem never skips another, cancelling resets temporary discard choices, and newer note edits
/// occurring during async flushes are always rechecked before exit.
/// </summary>
public static class ShutdownCoordinator
{
    public static async Task<bool> RunAsync(
        Func<bool> hasUnsavedNotes,
        Func<Task<bool>> flushNotesAsync,
        Func<ShutdownFailureChoice> promptNotesFailure,
        Func<Task<bool>> flushTimerAsync,
        Func<ShutdownFailureChoice> promptTimerFailure,
        Action cancelTimerShutdown,
        Func<Task<bool>>? flushSettingsAsync = null,
        Func<ShutdownFailureChoice>? promptSettingsFailure = null,
        Func<bool>? hasUnsavedSettings = null,
        Func<Task<ShutdownFailureChoice>>? promptSettingsFailureAsync = null)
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
        var allowDiscardSettings = flushSettingsAsync is null;
        var timerFlushed = false;
        var settingsFlushed = flushSettingsAsync is null;

        while (true)
        {
            while (!allowDiscardNotes && hasUnsavedNotes())
            {
                if (await flushNotesAsync().ConfigureAwait(true))
                {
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

            if (!allowDiscardSettings && !settingsFlushed && flushSettingsAsync is not null)
            {
                var settingsSaved = await flushSettingsAsync().ConfigureAwait(true);
                if (settingsSaved)
                {
                    settingsFlushed = true;
                }
                else
                {
                    var choice = promptSettingsFailureAsync is not null
                        ? await promptSettingsFailureAsync().ConfigureAwait(true)
                        : (promptSettingsFailure?.Invoke() ?? ShutdownFailureChoice.Discard);
                    switch (choice)
                    {
                        case ShutdownFailureChoice.Cancel:
                            if (timerFlushed)
                            {
                                cancelTimerShutdown();
                            }

                            return false;
                        case ShutdownFailureChoice.Discard:
                            allowDiscardSettings = true;
                            break;
                        case ShutdownFailureChoice.Retry:
                            continue;
                    }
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

            // Recheck notes and settings after async flushes in case new edits arrived during timer persistence.
            if (!allowDiscardNotes && hasUnsavedNotes())
            {
                continue;
            }

            if (!allowDiscardSettings && hasUnsavedSettings is not null && hasUnsavedSettings())
            {
                settingsFlushed = false;
                continue;
            }

            return true;
        }
    }
}
