using System.IO;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Widgets;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class WidgetsSettingsViewModelTests
{
    private sealed class FakeSettingsStore : ISettingsStore
    {
        private MoxiSettings _settings;
        public bool FailSaves { get; set; }

        public FakeSettingsStore(MoxiSettings? initial = null)
        {
            _settings = initial ?? new MoxiSettings();
        }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_settings);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailSaves)
            {
                throw new IOException("Simulated disk error");
            }

            _settings = settings;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ReorderMoveHideRestore_PersistsCleanly()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new WidgetsSettingsViewModel(service, action => action());

        // Primary full blocks direct promote.
        Assert.False(vm.TryReorderOrMove(WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary));
        Assert.True(vm.HasStatusMessage);

        // Hide Focus Timer, promote Calendar.
        vm.HideWidgetCommand.Execute(WidgetLayoutSettings.TimerWidgetId);
        Assert.True(vm.TryReorderOrMove(WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary, 1));
        Assert.True(await vm.FlushPendingAsync());

        Assert.Equal(WidgetPlacement.Hidden, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.TimerWidgetId));
        Assert.Equal(WidgetPlacement.Primary, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.CalendarWidgetId));

        // Restore Timer to More.
        vm.RestoreWidgetCommand.Execute(WidgetLayoutSettings.TimerWidgetId);
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(WidgetPlacement.More, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.TimerWidgetId));
    }

    [Fact]
    public async Task HideClipboard_ShowsConsentPreservedNotice()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new WidgetsSettingsViewModel(service, action => action());
        vm.HideWidgetCommand.Execute(WidgetLayoutSettings.ClipboardWidgetId);
        Assert.Contains("consent", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.True(await vm.FlushPendingAsync());
    }

    [Fact]
    public async Task ResetLayout_PreservesUnrelatedGeneralAndAppearanceSettings()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Theme = "Light",
            HoverDelayMs = 450,
            Appearance = new AppearanceSettings { AccentColorHex = "#66D9B3" },
            Widgets = new WidgetLayoutSettings
            {
                AutoShowActiveMedia = false,
                DefaultWidgetId = WidgetLayoutSettings.CalendarWidgetId,
            },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new WidgetsSettingsViewModel(service, action => action());
        Assert.True(await vm.ConfirmResetLayoutAsync());

        Assert.True(service.Current.Widgets.AutoShowActiveMedia);
        Assert.Equal(WidgetLayoutSettings.AutomaticDefaultWidget, service.Current.Widgets.DefaultWidgetId);
        Assert.Equal("Light", service.Current.Theme);
        Assert.Equal(450, service.Current.HoverDelayMs);
        Assert.Equal("#66D9B3", service.Current.Appearance.AccentColorHex);
    }

    [Fact]
    public async Task FailedResetAndRetry_RetainsIntentUntilStorageRecovers()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Widgets = new WidgetLayoutSettings { AutoShowActiveMedia = false },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new WidgetsSettingsViewModel(service, action => action());
        store.FailSaves = true;

        Assert.False(await vm.ConfirmResetLayoutAsync());
        Assert.True(vm.HasSaveError);
        Assert.True(vm.HasPendingChanges);
        Assert.False(service.Current.Widgets.AutoShowActiveMedia);

        store.FailSaves = false;
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasSaveError);
        Assert.True(service.Current.Widgets.AutoShowActiveMedia);
    }

    [Fact]
    public void SettingsSearchCatalog_FindsWidgetsEntries()
    {
        Assert.Contains(SettingsSearchCatalog.Search("widgets"), x => x.Section == SettingsSectionId.Widgets);
        Assert.Contains(SettingsSearchCatalog.Search("reorder"), x => x.Section == SettingsSectionId.Widgets);
        Assert.Contains(SettingsSearchCatalog.Search("auto"), x => x.Section == SettingsSectionId.Widgets);
        Assert.Contains(SettingsSearchCatalog.Search("default"), x => x.Section == SettingsSectionId.Widgets);
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public event EventHandler<ClipboardCapture>? TextCaptured { add { } remove { } }
        public bool StartMonitoring()
        {
            IsMonitoring = true;
            return true;
        }
        public void StopMonitoring() => IsMonitoring = false;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public bool TrySetText(string text) => true;
        public void Dispose() => StopMonitoring();
    }

    [Fact]
    public async Task HiddenClipboardControls_SyncStatusPauseResumeAndDisableWithoutExposingContent()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var clipService = new FakeClipboardService();
        using var clipVm = new ClipboardViewModel(clipService, new ClipboardHistory());
        using var vm = new WidgetsSettingsViewModel(service, action => action(), clipVm);

        Assert.False(vm.IsClipboardHidden);
        Assert.Equal("Disabled", vm.ClipboardMonitoringStatus);

        // Hide Clipboard while disabled: never enables monitoring.
        vm.HideWidgetCommand.Execute(WidgetLayoutSettings.ClipboardWidgetId);
        Assert.True(vm.IsClipboardHidden);
        Assert.Equal("Disabled", vm.ClipboardMonitoringStatus);
        Assert.False(clipService.IsMonitoring);

        // Enable externally (simulating prior consent); status synchronizes live.
        clipVm.EnableCommand.Execute(null);
        Assert.Equal("Active", vm.ClipboardMonitoringStatus);
        Assert.True(vm.CanPauseClipboard);

        // Pause & Resume through Widgets Settings controls.
        vm.PauseClipboardCommand.Execute(null);
        Assert.Equal("Paused", vm.ClipboardMonitoringStatus);
        Assert.True(vm.CanResumeClipboard);

        vm.ResumeClipboardCommand.Execute(null);
        Assert.Equal("Active", vm.ClipboardMonitoringStatus);

        // Disable & erase stops monitoring and clears state.
        vm.ConfirmDisableClipboardCommand.Execute(null);
        Assert.Equal("Disabled", vm.ClipboardMonitoringStatus);
        Assert.False(clipService.IsMonitoring);
        Assert.True(await vm.FlushPendingAsync());
    }

    [Fact]
    public async Task FailedReset_ThenNewerLayoutEdit_RetryPreservesNewerEdit()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Widgets = new WidgetLayoutSettings { AutoShowActiveMedia = false },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new WidgetsSettingsViewModel(service, action => action());
        store.FailSaves = true;
        Assert.False(await vm.ConfirmResetLayoutAsync());

        store.FailSaves = false;
        vm.HideWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
        Assert.True(await vm.FlushPendingAsync());

        Assert.Equal(WidgetPlacement.Hidden, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.CalendarWidgetId));
    }

    [Fact]
    public async Task ReorderingAndVisibilityChanges_ReuseCachedRowInstances_AndUpdateStateInPlace()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new WidgetsSettingsViewModel(service, action => action());
        var notesRow = vm.PrimaryItems.First(r => r.WidgetId == WidgetLayoutSettings.NotesWidgetId);
        var calendarRow = vm.MoreItems.First(r => r.WidgetId == WidgetLayoutSettings.CalendarWidgetId);

        // Reorder within Primary: Notes moves down and up
        vm.MoveDownCommand.Execute(WidgetLayoutSettings.NotesWidgetId);
        Assert.Same(notesRow, vm.PrimaryItems.First(r => r.WidgetId == WidgetLayoutSettings.NotesWidgetId));
        vm.MoveUpCommand.Execute(WidgetLayoutSettings.NotesWidgetId);
        Assert.Same(notesRow, vm.PrimaryItems.First(r => r.WidgetId == WidgetLayoutSettings.NotesWidgetId));

        // Hide and restore Calendar: same row instance is reused and flags update
        vm.HideWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
        var hiddenRow = vm.HiddenItems.First(r => r.WidgetId == WidgetLayoutSettings.CalendarWidgetId);
        Assert.Same(calendarRow, hiddenRow);
        Assert.True(calendarRow.IsHidden);
        Assert.True(calendarRow.CanRestore);

        vm.RestoreWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
        var restoredRow = vm.MoreItems.First(r => r.WidgetId == WidgetLayoutSettings.CalendarWidgetId);
        Assert.Same(calendarRow, restoredRow);
        Assert.False(calendarRow.IsHidden);
        Assert.True(calendarRow.IsInMore);

        Assert.True(await vm.FlushPendingAsync());
    }
}
