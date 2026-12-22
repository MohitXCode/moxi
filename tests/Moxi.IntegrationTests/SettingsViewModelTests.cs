using System.IO;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class SettingsViewModelTests
{
    [Fact]
    public async Task GeneralSettings_SavesTogglesImmediately_DebouncesSliders_AndSynchronizes()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(40), uiDispatch: static a => a());

        vm.General.HoverToExpand = false;
        await WaitForAsync(() => !service.Current.HoverToExpand);
        Assert.Equal(1, store.SaveCount);

        // No-op update does not trigger extra disk writes.
        await service.UpdateAsync(s => s with { HoverToExpand = false });
        Assert.Equal(1, store.SaveCount);

        // Rapid slider drags coalesce into one persisted write.
        vm.General.HoverDelayMs = 200;
        vm.General.HoverDelayMs = 300;
        vm.General.HoverDelayMs = 450;
        await WaitForAsync(() => service.Current.HoverDelayMs == 450);
        Assert.Equal(2, store.SaveCount);

        // Calendar preferences stay synchronized on the same service.
        vm.General.CalendarFirstDayOfWeek = "Monday";
        vm.General.CalendarShowWeekNumbers = true;
        await WaitForAsync(() => service.Current.CalendarShowWeekNumbers && service.Current.CalendarFirstDayOfWeek == "Monday");
    }

    [Fact]
    public async Task GeneralSettings_SliderFollowedImmediatelyByToggle_PreservesPendingSliderValue()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(500), uiDispatch: static a => a());

        vm.General.HoverDelayMs = 600;
        Assert.True(vm.General.HasPendingSliderChanges);

        vm.General.RespectReducedMotion = false;
        await WaitForAsync(() => !service.Current.RespectReducedMotion);

        Assert.Equal(600, vm.General.HoverDelayMs);

        var flushed = await vm.FlushPendingAsync();
        Assert.True(flushed);
        Assert.Equal(600, service.Current.HoverDelayMs);
        Assert.False(service.Current.RespectReducedMotion);
        Assert.False(vm.General.HasPendingChanges);
    }

    [Fact]
    public async Task GeneralSettings_TwoSlidersAndExternalCalendarUpdate_PreserveAllChanges()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(500), uiDispatch: static a => a());

        vm.General.HoverDelayMs = 425;
        vm.General.CollapseDelayMs = 1200;

        await service.UpdateAsync(s => s with { CalendarShowWeekNumbers = true });

        Assert.Equal(425, vm.General.HoverDelayMs);
        Assert.Equal(1200, vm.General.CollapseDelayMs);
        Assert.True(vm.General.CalendarShowWeekNumbers);

        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(425, store.Current.HoverDelayMs);
        Assert.Equal(1200, store.Current.CollapseDelayMs);
        Assert.True(store.Current.CalendarShowWeekNumbers);
    }

    [Fact]
    public async Task GeneralSettings_FailedSliderFlush_RetriesWithoutReediting_AndClearsError()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(500), uiDispatch: static a => a());

        // 1. Set slider to 700 and fail persistence.
        vm.General.HoverDelayMs = 700;
        store.FailNextSave = true;

        // 2. FlushPendingAsync must return false and retain 700 + error.
        Assert.False(await vm.FlushPendingAsync());
        Assert.True(vm.General.HasSaveError);
        Assert.Equal(700, vm.General.HoverDelayMs);
        Assert.Equal(MoxiSettings.DefaultHoverDelayMs, service.Current.HoverDelayMs);

        // 3. Restore storage availability and call FlushPendingAsync WITHOUT reassigning HoverDelayMs.
        store.FailNextSave = false;
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(700, service.Current.HoverDelayMs);
        Assert.False(vm.General.HasSaveError);
        Assert.False(vm.General.HasPendingChanges);

        // 4. Dispose while debounce pending cancels cleanly without throwing.
        vm.General.CollapseDelayMs = 900;
        vm.Dispose();
        Assert.Equal(MoxiSettings.DefaultCollapseDelayMs, service.Current.CollapseDelayMs);
    }

    [Fact]
    public async Task GeneralSettings_FailedDiscreteToggle_RetriesWithoutReediting_AndDiscardReverts()
    {
        var store = new CountingSettingsStore { FailNextSave = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(500), uiDispatch: static a => a());

        // Toggle fails -> intent retained and FlushPendingAsync returns false.
        vm.General.HoverToExpand = false;
        await WaitForAsync(() => vm.General.HasSaveError);
        Assert.False(vm.General.HoverToExpand);
        Assert.True(service.Current.HoverToExpand);
        Assert.True(vm.General.HasPendingChanges);
        Assert.False(await vm.FlushPendingAsync());

        // Retry WITHOUT reassigning HoverToExpand persists false and clears error.
        store.FailNextSave = false;
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(service.Current.HoverToExpand);
        Assert.False(vm.General.HasSaveError);
        Assert.False(vm.General.HasPendingChanges);

        // Explicit discard reverts a failed edit back to authoritative state.
        store.FailNextSave = true;
        vm.General.RespectReducedMotion = false;
        await WaitForAsync(() => vm.General.HasSaveError);
        vm.General.DiscardPendingChanges();
        Assert.True(vm.General.RespectReducedMotion);
        Assert.False(vm.General.HasSaveError);
        Assert.False(vm.General.HasPendingChanges);
    }

    [Fact]
    public async Task GeneralSettings_DelayedDiscreteWrite_IsAwaitedByFlushPendingAsync()
    {
        var saveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new DelayedSettingsStore(saveStarted, releaseSave);
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(500), uiDispatch: static a => a());

        vm.General.HoverToExpand = false;
        await saveStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(vm.General.HasPendingChanges);

        var flushTask = vm.FlushPendingAsync();
        Assert.False(flushTask.IsCompleted);

        releaseSave.SetResult();
        Assert.True(await flushTask.WaitAsync(TimeSpan.FromSeconds(2)));
        Assert.False(service.Current.HoverToExpand);
        Assert.False(vm.General.HasPendingChanges);
    }

    [Fact]
    public void Search_FiltersCaseInsensitively_Navigates_AndHandlesNoResults()
    {
        using var service = new MoxiSettingsService(new CountingSettingsStore());
        using var vm = new SettingsViewModel(service, uiDispatch: static a => a());

        vm.SearchText = "ISO";
        Assert.True(vm.IsSearching);
        Assert.True(vm.HasSearchResults);
        Assert.Contains(vm.SearchResults, r => r.Id == "calendar-week-numbers");

        vm.OpenSearchResult(vm.SearchResults[0]);
        Assert.Equal(SettingsSectionId.General, vm.SelectedSection);
        Assert.Equal("calendar-week-numbers", vm.HighlightedSettingId);
        Assert.False(vm.IsSearching);

        vm.SearchText = "nonexistent-xyz-setting";
        Assert.True(vm.HasNoSearchResults);
    }

    [Fact]
    public async Task JsonSettingsStore_HandlesEmptyCorruptAndFutureSchema_SafelyInReadOnlyMode()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"moxi-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "settings.json");
        try
        {
            await File.WriteAllTextAsync(path, "   ");
            var store = new JsonSettingsStore(path);
            using var service = new MoxiSettingsService(store);
            var recovered = await service.LoadAsync();
            Assert.Equal(MoxiSettings.CurrentSchemaVersion, recovered.SchemaVersion);
            Assert.Equal(SettingsLoadStatus.RecoveredFromCorruption, service.LoadState.Status);
            Assert.False(service.IsReadOnly);
            Assert.NotEmpty(Directory.GetFiles(tempDir, "*.corrupt.bak"));

            await File.WriteAllTextAsync(path, "{ broken json");
            await service.LoadAsync();
            Assert.Equal(2, Directory.GetFiles(tempDir, "*.corrupt.bak").Length);

            const string futureJson = """{ "schemaVersion": 42, "hoverToExpand": false }""";
            await File.WriteAllTextAsync(path, futureJson);
            await service.LoadAsync();
            Assert.Equal(SettingsLoadStatus.ReadOnlyUnsupportedSchema, service.LoadState.Status);
            Assert.True(service.IsReadOnly);
            await Assert.ThrowsAsync<SettingsReadOnlyException>(() =>
                service.UpdateAsync(s => s with { HoverToExpand = false }));
            Assert.Equal(futureJson, await File.ReadAllTextAsync(path));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ShutdownCoordinator_FlushesSettings_AndSupportsRetryAndCancel()
    {
        var settingsAttempts = 0;
        var cancelCalled = false;

        var cancelled = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => false,
            flushNotesAsync: () => Task.FromResult(true),
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => Task.FromResult(true),
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => cancelCalled = true,
            flushSettingsAsync: () => Task.FromResult(false),
            promptSettingsFailure: () => ShutdownFailureChoice.Cancel);
        Assert.False(cancelled);
        Assert.False(cancelCalled);

        var retried = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => false,
            flushNotesAsync: () => Task.FromResult(true),
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => Task.FromResult(true),
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => cancelCalled = true,
            flushSettingsAsync: () => Task.FromResult(++settingsAttempts >= 2),
            promptSettingsFailure: () => ShutdownFailureChoice.Retry);
        Assert.True(retried);
        Assert.Equal(2, settingsAttempts);
    }

    [Fact]
    public async Task ShutdownCoordinator_RechecksSettingsEditedDuringTimerFlush()
    {
        var settingsFlushes = 0;
        var hasDirtySettings = false;
        var timerFlushes = 0;

        var canExit = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => false,
            flushNotesAsync: () => Task.FromResult(true),
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () =>
            {
                timerFlushes++;
                if (timerFlushes == 1)
                {
                    // Simulate user modifying Settings while Focus Timer persistence is running.
                    hasDirtySettings = true;
                }

                return Task.FromResult(true);
            },
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => { },
            flushSettingsAsync: () =>
            {
                settingsFlushes++;
                hasDirtySettings = false;
                return Task.FromResult(true);
            },
            promptSettingsFailure: () => ShutdownFailureChoice.Cancel,
            hasUnsavedSettings: () => hasDirtySettings);

        Assert.True(canExit);
        Assert.Equal(2, settingsFlushes);
        Assert.False(hasDirtySettings);
    }

    [Fact]
    public async Task ShutdownCoordinator_ErrorWithoutPendingEdits_DoesNotLoopInfinitely()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(200), uiDispatch: static a => a());

        // Simulate an informational error visible with zero unresolved edits pending.
        vm.General.SaveError = "Informational error with nothing left to save.";
        Assert.True(vm.General.HasSaveError);
        Assert.False(vm.General.HasPendingChanges);

        var flushCalls = 0;
        var canExit = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => false,
            flushNotesAsync: () => Task.FromResult(true),
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => Task.FromResult(true),
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => { },
            flushSettingsAsync: async () =>
            {
                flushCalls++;
                return await vm.FlushPendingAsync();
            },
            promptSettingsFailure: () => ShutdownFailureChoice.Cancel,
            hasUnsavedSettings: () => vm.General.HasPendingChanges);

        Assert.True(canExit);
        Assert.Equal(1, flushCalls);
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException("Timed out waiting for settings condition.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class CountingSettingsStore : ISettingsStore
    {
        private int _saveCount;

        public int SaveCount => Volatile.Read(ref _saveCount);

        public bool FailNextSave { get; set; }

        public MoxiSettings Current { get; private set; } = new();

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailNextSave)
            {
                throw new IOException("Simulated write failure.");
            }

            Interlocked.Increment(ref _saveCount);
            Current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class DelayedSettingsStore(TaskCompletionSource saveStarted, TaskCompletionSource releaseSave) : ISettingsStore
    {
        public MoxiSettings Current { get; private set; } = new();

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public async Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            saveStarted.TrySetResult();
            await releaseSave.Task.ConfigureAwait(false);
            Current = settings;
        }
    }
}
