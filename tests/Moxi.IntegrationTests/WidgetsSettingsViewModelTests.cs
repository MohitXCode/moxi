using System.IO;
using Moxi.App.ViewModels.Settings;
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
}
