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

        // Adjust slider (not yet flushed because debounce is 500 ms).
        vm.General.HoverDelayMs = 600;
        Assert.True(vm.General.HasPendingSliderChanges);

        // Immediately flip a discrete toggle (saves immediately & raises SettingsChanged with old HoverDelayMs=100).
        vm.General.RespectReducedMotion = false;
        await WaitForAsync(() => !service.Current.RespectReducedMotion);

        // Pending slider value MUST NOT be clobbered back to 100.
        Assert.Equal(600, vm.General.HoverDelayMs);

        // Flushing persists both values cleanly.
        var flushed = await vm.FlushPendingAsync();
        Assert.True(flushed);
        Assert.Equal(600, service.Current.HoverDelayMs);
        Assert.False(service.Current.RespectReducedMotion);
        Assert.False(vm.General.HasPendingSliderChanges);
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

        // Simulate external Calendar widget update while both sliders are pending.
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
    public async Task GeneralSettings_SaveFailure_RollsBackAndShowsError_ThenRecovers()
    {
        var store = new CountingSettingsStore { FailNextSave = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());

        vm.General.HoverToExpand = false;
        await WaitForAsync(() => vm.General.HasSaveError);
        Assert.True(vm.General.HoverToExpand);
        Assert.True(service.Current.HoverToExpand);

        store.FailNextSave = false;
        vm.General.HoverToExpand = false;
        await WaitForAsync(() => !vm.General.HasSaveError && !service.Current.HoverToExpand);
        Assert.False(vm.General.HoverToExpand);
    }

    [Fact]
    public async Task GeneralSettings_FailedFlushAndRetry_AndDisposalSafety()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(500), uiDispatch: static a => a());

        vm.General.HoverDelayMs = 700;
        store.FailNextSave = true;
        Assert.False(await vm.FlushPendingAsync());
        Assert.True(vm.General.HasSaveError);
        Assert.Equal(MoxiSettings.DefaultHoverDelayMs, service.Current.HoverDelayMs);

        store.FailNextSave = false;
        vm.General.HoverDelayMs = 700;
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.General.HasSaveError);
        Assert.Equal(700, service.Current.HoverDelayMs);

        // Dispose while debounce pending must cancel cleanly without throwing.
        vm.General.CollapseDelayMs = 900;
        vm.Dispose();
        Assert.Equal(MoxiSettings.DefaultCollapseDelayMs, service.Current.CollapseDelayMs);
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
            // Empty file backs up and recovers.
            await File.WriteAllTextAsync(path, "   ");
            var store = new JsonSettingsStore(path);
            using var service = new MoxiSettingsService(store);
            var recovered = await service.LoadAsync();
            Assert.Equal(MoxiSettings.CurrentSchemaVersion, recovered.SchemaVersion);
            Assert.Equal(SettingsLoadStatus.RecoveredFromCorruption, service.LoadState.Status);
            Assert.False(service.IsReadOnly);
            Assert.NotEmpty(Directory.GetFiles(tempDir, "*.corrupt.bak"));

            // Malformed JSON backs up with a unique second filename.
            await File.WriteAllTextAsync(path, "{ broken json");
            await service.LoadAsync();
            Assert.Equal(2, Directory.GetFiles(tempDir, "*.corrupt.bak").Length);

            // Unsupported future schema enters read-only mode and blocks writes from every entry point.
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

        // Cancel on first failure keeps app open.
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

        // Retry succeeds on second attempt.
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
}
