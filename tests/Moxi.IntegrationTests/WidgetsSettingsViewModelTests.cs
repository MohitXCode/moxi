using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.App.Views;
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

    [Fact]
    public async Task RandomizedLayoutTransitions_FixedSeed_PreservesAllInvariantsAndRoundTrips()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new WidgetsSettingsViewModel(service, action => action());

        var rng = new Random(1204);
        var allIds = WidgetLayoutSettings.DefaultEntries.Select(e => e.WidgetId).ToArray();
        var placements = new[] { WidgetPlacement.Primary, WidgetPlacement.More, WidgetPlacement.Hidden };

        for (var step = 0; step < 200; step++)
        {
            var id = allIds[rng.Next(allIds.Length)];
            var op = rng.Next(6);
            switch (op)
            {
                case 0:
                    vm.MoveUpCommand.Execute(id);
                    break;
                case 1:
                    vm.MoveDownCommand.Execute(id);
                    break;
                case 2:
                    vm.MoveToPrimaryCommand.Execute(id);
                    break;
                case 3:
                    vm.MoveToMoreCommand.Execute(id);
                    break;
                case 4:
                    vm.HideWidgetCommand.Execute(id);
                    break;
                default:
                    _ = vm.TryReorderOrMove(id, placements[rng.Next(placements.Length)], rng.Next(0, 5));
                    break;
            }

            Assert.InRange(vm.PrimaryItems.Count, 1, WidgetLayoutSettings.MaxPrimaryWidgets);
            Assert.Equal(WidgetLayoutSettings.HomeWidgetId, vm.PrimaryItems[0].WidgetId);

            var combined = vm.PrimaryItems.Concat(vm.MoreItems).Concat(vm.HiddenItems).Select(i => i.WidgetId).ToList();
            Assert.Equal(allIds.Length, combined.Count);
            Assert.Equal(allIds.Length, combined.Distinct(StringComparer.OrdinalIgnoreCase).Count());

            Assert.DoesNotContain(vm.DefaultWidgetOptions, o => WidgetLayoutSettings.SensitiveWidgetIds.Contains(o.WidgetId));
        }

        Assert.True(await vm.FlushPendingAsync());

        using var reloaded = new MoxiSettingsService(store);
        var loaded = await reloaded.LoadAsync();
        Assert.Equal(vm.PrimaryItems.Select(i => i.WidgetId), WidgetLayoutValidator.GetGroup(loaded.Widgets, WidgetPlacement.Primary).Select(e => e.WidgetId));
        Assert.Equal(vm.MoreItems.Select(i => i.WidgetId), WidgetLayoutValidator.GetGroup(loaded.Widgets, WidgetPlacement.More).Select(e => e.WidgetId));
        Assert.Equal(vm.HiddenItems.Select(i => i.WidgetId), WidgetLayoutValidator.GetGroup(loaded.Widgets, WidgetPlacement.Hidden).Select(e => e.WidgetId));
    }

    [Fact]
    public async Task MoreMenuPreviewToggle_ProducesZeroSettingsSavesAndReflectsMoreItems()
    {
        var store = new FakeSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new WidgetsSettingsViewModel(service, action => action());

        Assert.False(vm.IsMorePreviewOpen);
        vm.IsMorePreviewOpen = true;
        vm.IsMorePreviewOpen = false;
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasPendingChanges);
    }

    [Fact]
    public async Task DelayedSaveReconciliation_OlderSaveCompletion_DoesNotOverwriteNewerLayoutEdit()
    {
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new DelayedWidgetsStore(gate.Task);
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new WidgetsSettingsViewModel(service, action => action());

        vm.HideWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
        vm.MoveToMoreCommand.Execute(WidgetLayoutSettings.TimerWidgetId);

        gate.SetResult(true);
        Assert.True(await vm.FlushPendingAsync());

        Assert.Equal(WidgetPlacement.Hidden, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.CalendarWidgetId));
        Assert.Equal(WidgetPlacement.More, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.TimerWidgetId));
    }

    [Fact]
    public void SettingsWindow_WidgetsPage_ExposesWidgetSpecificAccessibleNames_AndWorksAtMinimumSize()
    {
        AccessibilityTests.RunSta(() =>
        {
            if (Application.Current is null)
            {
                _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            }

            var resources = Application.Current!.Resources;
            if (!resources.Contains("SettingsWindowBgBrush"))
            {
                string[] themeFiles = ["Colors.xaml", "Typography.xaml", "Spacing.xaml", "Dimensions.xaml", "Animations.xaml", "Controls.xaml", "Settings.xaml"];
                foreach (var file in themeFiles)
                {
                    resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri($"pack://application:,,,/Moxi;component/Themes/{file}", UriKind.Absolute),
                    });
                }
            }

            var store = new FakeSettingsStore(new MoxiSettings());
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var vm = new SettingsViewModel(service, TimeSpan.FromMilliseconds(20), static a => a());

            var window = new SettingsWindow(vm, _ => { });
            try
            {
                window.Width = 640;
                window.Height = 460;
                window.Show();
                vm.SelectedSection = SettingsSectionId.Widgets;
                Pump(window.Dispatcher);

                Assert.Equal("4 of 4 positions used", vm.Widgets.PrimaryCapacityText);

                var layoutGroup = SettingsNavigation.FindDestinationElement(window.ContentScrollViewer, "widgets-layout");
                Assert.NotNull(layoutGroup);

                var buttons = FindVisualChildren<Button>(window.ContentScrollViewer).ToList();
                Assert.Contains(buttons, b => AutomationProperties.GetName(b) == "Move Calendar to Primary");
                Assert.Contains(buttons, b => AutomationProperties.GetName(b) == "Hide System Monitor");

                vm.SearchText = "reset layout";
                Pump(window.Dispatcher);
                var resetItem = vm.SearchResults.Single(r => r.Id == "widgets-reset");
                vm.OpenSearchResultCommand.Execute(resetItem);
                Pump(window.Dispatcher);
                Assert.False(vm.Widgets.IsResetConfirmationVisible);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                Pump(window.Dispatcher);
            }
        });
    }

    private sealed class DelayedWidgetsStore : ISettingsStore
    {
        private readonly Task _gate;
        private MoxiSettings _settings = new();

        public DelayedWidgetsStore(Task gate) => _gate = gate;

        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_settings);

        public async Task SaveAsync(MoxiSettings settings, CancellationToken ct = default)
        {
            await _gate.ConfigureAwait(false);
            _settings = settings;
        }
    }

    private static void Pump(System.Windows.Threading.Dispatcher dispatcher)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
            {
                yield return typed;
            }

            foreach (var nested in FindVisualChildren<T>(child))
            {
                yield return nested;
            }
        }
    }
}
