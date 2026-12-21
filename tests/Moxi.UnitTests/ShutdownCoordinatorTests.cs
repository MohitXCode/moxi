using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.UnitTests;

public sealed class ShutdownCoordinatorTests
{
    [Fact]
    public async Task NotesDiscard_DoesNotSkipTimerPersistence_AndTimerFailureCancelsCleanly()
    {
        var notesDirty = true;
        var timerFlushCalls = 0;
        var timerCancelled = false;

        var result = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => notesDirty,
            flushNotesAsync: () => Task.FromResult(false),
            promptNotesFailure: () => ShutdownFailureChoice.Discard,
            flushTimerAsync: () =>
            {
                timerFlushCalls++;
                return Task.FromResult(false);
            },
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => timerCancelled = true);

        Assert.False(result);
        Assert.Equal(1, timerFlushCalls);
        Assert.True(timerCancelled);
    }

    [Fact]
    public async Task NewNoteEditDuringTimerFlush_IsRecheckedAndPersistedBeforeExit()
    {
        var notesDirty = false;
        var noteFlushCalls = 0;
        var timerFlushCalls = 0;

        var result = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => notesDirty,
            flushNotesAsync: () =>
            {
                noteFlushCalls++;
                notesDirty = false;
                return Task.FromResult(true);
            },
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () =>
            {
                timerFlushCalls++;
                // Simulate user editing a note while timer persistence is running.
                notesDirty = true;
                return Task.FromResult(true);
            },
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => { });

        Assert.True(result);
        Assert.Equal(1, timerFlushCalls);
        Assert.Equal(1, noteFlushCalls);
    }

    [Fact]
    public async Task BothSubsystemsFail_RetrySucceeds_AndSecondExitStartsFresh()
    {
        var notesDirty = true;
        var notesAttempts = 0;
        var timerAttempts = 0;

        // First attempt: cancel on timer failure after discarding notes.
        var first = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => notesDirty,
            flushNotesAsync: () => Task.FromResult(false),
            promptNotesFailure: () => ShutdownFailureChoice.Discard,
            flushTimerAsync: () => Task.FromResult(false),
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => { });
        Assert.False(first);

        // Second attempt must NOT inherit the previous discard decision.
        var second = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => notesDirty,
            flushNotesAsync: () =>
            {
                notesAttempts++;
                if (notesAttempts == 2)
                {
                    notesDirty = false;
                    return Task.FromResult(true);
                }

                return Task.FromResult(false);
            },
            promptNotesFailure: () => ShutdownFailureChoice.Retry,
            flushTimerAsync: () =>
            {
                timerAttempts++;
                return Task.FromResult(timerAttempts == 2);
            },
            promptTimerFailure: () => ShutdownFailureChoice.Retry,
            cancelTimerShutdown: () => { });

        Assert.True(second);
        Assert.Equal(2, notesAttempts);
        Assert.Equal(2, timerAttempts);
    }
}
