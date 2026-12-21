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
    public async Task JsonSettingsStore_BacksUpCorruptFile_AndPreservesFutureSchema()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"moxi-cfg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var path = Path.Combine(tempDir, "settings.json");
        try
        {
            await File.WriteAllTextAsync(path, "{ broken json");
            var store = new JsonSettingsStore(path);
            var recovered = await store.LoadAsync();
            Assert.Equal(MoxiSettings.CurrentSchemaVersion, recovered.SchemaVersion);
            Assert.NotEmpty(Directory.GetFiles(tempDir, "*.corrupt.bak"));

            await File.WriteAllTextAsync(path, """{ "schemaVersion": 42 }""");
            await Assert.ThrowsAsync<UnsupportedSettingsSchemaException>(() => store.LoadAsync());
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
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
