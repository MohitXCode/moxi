using System.Collections.Concurrent;
using System.IO;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Notes;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Shortcuts;
using Moxi.Core.Timer;
using Moxi.Core.Widgets;
using Moxi.Platform.Windows.Notes;
using Moxi.Platform.Windows.Privacy;
using Moxi.Platform.Windows.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class SettingsAcceptanceTests
{
    [Fact]
    public async Task CrossPage_AppearanceAndBehavior_DelayedPersistence_BothSurviveCloseAndReopen()
    {
        var store = new ControlledSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var winSvc = new StubWindowService();
        using (var vm1 = new SettingsViewModel(
            service,
            debounceDelay: TimeSpan.FromMilliseconds(20),
            uiDispatch: a => a(),
            startupService: new StubStartupService(),
            windowService: winSvc,
            shortcutRegistrationService: new StubShortcutService()))
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            store.DelayNextSave = gate;
            vm1.Appearance.Theme = "Light";
            vm1.Behavior!.MonitorMode = DisplaySelectionPolicy.ModeSpecific;
            vm1.Behavior.PreferredMonitorDeviceName = @"\\.\DISPLAY2";

            gate.SetResult();
            Assert.True(await vm1.FlushPendingAsync());
        }

        using var vm2 = new SettingsViewModel(
            service,
            uiDispatch: a => a(),
            startupService: new StubStartupService(),
            windowService: winSvc,
            shortcutRegistrationService: new StubShortcutService());

        Assert.Equal("Light", vm2.Appearance.Theme);
        Assert.Equal(DisplaySelectionPolicy.ModeSpecific, vm2.Behavior!.MonitorMode);
        Assert.Equal(@"\\.\DISPLAY2", vm2.Behavior.PreferredMonitorDeviceName);
    }

    [Fact]
    public async Task CrossPage_WidgetsAndShortcuts_IndependentEditsSurvive()
    {
        var store = new ControlledSettingsStore(new MoxiSettings());
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var shortcuts = new StubShortcutService();
        using var vm = new SettingsViewModel(
            service,
            debounceDelay: TimeSpan.FromMilliseconds(15),
            uiDispatch: a => a(),
            startupService: new StubStartupService(),
            windowService: new StubWindowService(),
            shortcutRegistrationService: shortcuts);

        vm.Widgets.MoveToMoreCommand.Execute(WidgetLayoutSettings.TimerWidgetId);
        var nextGesture = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4B);
        Assert.True(await vm.Shortcuts.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, nextGesture));
        Assert.True(await vm.FlushPendingAsync());

        Assert.Equal(WidgetPlacement.More, Assert.Single(service.Current.Widgets.Entries, e => e.WidgetId == WidgetLayoutSettings.TimerWidgetId).Placement);
        Assert.Equal(nextGesture, service.Current.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);
    }

    [Fact]
    public async Task CrossPage_GeneralAndPrivacy_UnrelatedPreferencesIntact()
    {
        var h = CreatePrivacyHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            using var vm = new SettingsViewModel(
                h.SettingsService,
                debounceDelay: TimeSpan.FromMilliseconds(15),
                uiDispatch: a => a(),
                startupService: h.StartupSvc,
                windowService: new StubWindowService(),
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                clipboardViewModel: h.Clipboard);

            vm.General.HoverToExpand = false;
            Assert.True(await vm.FlushPendingAsync());

            await vm.Privacy!.EnableClipboardCommand.ExecuteAsync(null);
            vm.Privacy.GenerateDiagnosticReport();
            vm.Privacy.CopyDiagnosticReport();

            Assert.False(h.SettingsService.Current.HoverToExpand);
            Assert.True(h.Clipboard.IsEnabled);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task CrossPage_ResetDuringActiveStorageWrite_NoObsoleteValuesOrStaleCallbacks()
    {
        var writeEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writeGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store = new ControlledSettingsStore(new MoxiSettings());
        var h = CreatePrivacyHarness(store: store);
        try
        {
            await h.SettingsService.LoadAsync();
            var queued = new ConcurrentQueue<Action>();
            using var vm = new SettingsViewModel(
                h.SettingsService,
                debounceDelay: TimeSpan.FromMilliseconds(250),
                uiDispatch: a => queued.Enqueue(a),
                startupService: h.StartupSvc,
                windowService: new StubWindowService(),
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                clipboardViewModel: h.Clipboard);

            // First persist a non-default shortcut so both Behavior and Shortcuts have non-default state
            var customGesture = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Shift, 0x4D);
            var prepTask = vm.Shortcuts.ApplyRecordedGestureAsync(ShortcutAction.ToggleExpand, customGesture);
            while (!prepTask.IsCompleted)
            {
                while (queued.TryDequeue(out var next))
                {
                    next();
                }
                await Task.Yield();
            }
            Assert.True(await prepTask);

            // Arm the store gate and start an active storage write, waiting until it genuinely enters SaveAsync
            store.DelayNextSave = writeGate;
            store.OnSaveEntered = writeEntered;
            vm.Behavior!.HorizontalOffsetDip = -200;
            var flushTask = vm.FlushPendingAsync();
            await writeEntered.Task;

            // Request preference reset while the storage write is active and incomplete
            vm.Privacy!.RequestResetPreferencesConfirmationCommand.Execute(null);
            var confirmTask = vm.Privacy.ConfirmPendingActionAsync();

            // Release the delayed write gate so both active write and reset complete safely
            writeGate.SetResult();

            while (!flushTask.IsCompleted || !confirmTask.IsCompleted)
            {
                while (queued.TryDequeue(out var next))
                {
                    next();
                }
                await Task.Yield();
            }
            await flushTask;
            await confirmTask;

            while (queued.TryDequeue(out var next))
            {
                next();
            }

            var defaultGesture = ShortcutSettings.CreateDefault().GetBinding(ShortcutAction.ToggleExpand).Gesture;
            Assert.Equal(0, h.SettingsService.Current.Behavior.HorizontalOffsetDip);
            Assert.Equal(0, vm.Behavior.HorizontalOffsetDip);
            Assert.Equal(defaultGesture, h.SettingsService.Current.Shortcuts.GetBinding(ShortcutAction.ToggleExpand).Gesture);
            Assert.Equal(defaultGesture, vm.Shortcuts.Items.First(b => b.Action == ShortcutAction.ToggleExpand).Gesture);
            Assert.Equal(defaultGesture, h.ShortcutSvc.LastAppliedAll?.GetBinding(ShortcutAction.ToggleExpand).Gesture);
            Assert.False(h.StartupSvc.LastEnabled);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task CrossPage_ResetDuringDelayedWrite_OlderCallbackCannotRestoreObsoleteValues()
    {
        var h = CreatePrivacyHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            var queued = new Queue<Action>();
            using var vm = new SettingsViewModel(
                h.SettingsService,
                debounceDelay: TimeSpan.FromMilliseconds(250),
                uiDispatch: a => queued.Enqueue(a),
                startupService: h.StartupSvc,
                windowService: new StubWindowService(),
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                clipboardViewModel: h.Clipboard);

            // External update queues a UI callback, then user edits offset, then resets preferences
            await h.SettingsService.UpdateAsync(s => s with { Behavior = s.Behavior with { HorizontalOffsetDip = 120 } });
            var staleCallback = queued.Dequeue();
            vm.Behavior!.HorizontalOffsetDip = -200;

            vm.Privacy!.RequestResetPreferencesConfirmationCommand.Execute(null);
            var confirmTask = vm.Privacy.ConfirmPendingActionAsync();
            while (!confirmTask.IsCompleted)
            {
                while (queued.Count > 0)
                {
                    queued.Dequeue()();
                }
                await Task.Yield();
            }
            await confirmTask;

            staleCallback();
            while (queued.Count > 0)
            {
                queued.Dequeue()();
            }

            Assert.Equal(0, h.SettingsService.Current.Behavior.HorizontalOffsetDip);
            Assert.Equal(0, vm.Behavior.HorizontalOffsetDip);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task CrossPage_FailedWrites_PageSwitch_Retry_Discard_CancelShutdown_Reopen()
    {
        var store = new ControlledSettingsStore(new MoxiSettings()) { FailSaves = true };
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        var vm = new SettingsViewModel(
            service,
            debounceDelay: TimeSpan.FromMilliseconds(15),
            uiDispatch: a => a(),
            startupService: new StubStartupService(),
            windowService: new StubWindowService(),
            shortcutRegistrationService: new StubShortcutService());

        vm.General.HoverToExpand = false;
        Assert.False(await vm.FlushPendingAsync());
        Assert.True(vm.HasSaveError);

        // Switch pages while save error exists
        vm.SelectedSection = SettingsSectionId.Appearance;
        Assert.True(vm.HasSaveError);

        // Attempt shutdown through ShutdownCoordinator and choose Cancel
        var timerCancelled = false;
        var canExit = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => false,
            flushNotesAsync: () => Task.FromResult(true),
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => Task.FromResult(true),
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => timerCancelled = true,
            flushSettingsAsync: () => vm.FlushPendingAsync(),
            promptSettingsFailure: () => ShutdownFailureChoice.Cancel,
            hasUnsavedSettings: () => vm.HasPendingChanges);

        Assert.False(canExit);
        Assert.False(timerCancelled);
        Assert.True(vm.HasPendingChanges);
        Assert.True(vm.HasSaveError);

        // Discard restores authoritative state
        var discard = await vm.DiscardPendingChangesAsync();
        Assert.True(discard.Succeeded);
        Assert.True(vm.General.HoverToExpand);
        Assert.False(vm.HasPendingChanges);

        // Re-edit, fail once, then retry succeeds
        vm.Appearance.Theme = "Light";
        Assert.False(await vm.FlushPendingAsync());
        store.FailSaves = false;
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal("Light", service.Current.Theme);

        // Dispose and recreate SettingsViewModel reloaded from the isolated authoritative store
        vm.Dispose();
        using var reloadedService = new MoxiSettingsService(store);
        await reloadedService.LoadAsync();
        using var reopenedVm = new SettingsViewModel(
            reloadedService,
            debounceDelay: TimeSpan.FromMilliseconds(15),
            uiDispatch: a => a(),
            startupService: new StubStartupService(),
            windowService: new StubWindowService(),
            shortcutRegistrationService: new StubShortcutService());

        Assert.Equal("Light", reopenedVm.Appearance.Theme);
        Assert.True(reopenedVm.General.HoverToExpand);
    }

    [Fact]
    public async Task PrivacyConfirmation_ScenarioA_ClipboardAtCapacity_ReplacementTriggersReconfirmation()
    {
        var h = CreatePrivacyHarness();
        try
        {
            h.Clipboard.EnableCommand.Execute(null);
            var maxEntries = new ClipboardOptions().MaxEntries;
            for (var i = 0; i < maxEntries; i++)
            {
                h.ClipboardSvc.SimulateCapture($"entry-{i}");
            }

            PumpAppDispatcher();
            Assert.Equal(maxEntries, h.Clipboard.Entries.Count);

            h.PrivacyVm.RequestClearClipboardConfirmationCommand.Execute(null);
            Assert.True(h.PrivacyVm.HasPendingConfirmation);

            // Capture one more entry: count stays at 25, but HistoryRevision advances
            h.ClipboardSvc.SimulateCapture("entry-overflow-replacement");
            PumpAppDispatcher();
            Assert.Equal(maxEntries, h.Clipboard.Entries.Count);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Clipboard history updated", h.PrivacyVm.ConfirmationTitle);
            Assert.Equal(maxEntries, h.Clipboard.Entries.Count);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.Empty(h.Clipboard.Entries);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task PrivacyConfirmation_ScenarioB_ShelfSameCountReplacement_TriggersReconfirmation()
    {
        var h = CreatePrivacyHarness();
        try
        {
            var f1 = Path.Combine(h.RootDir, "shelf-a.txt");
            var f2 = Path.Combine(h.RootDir, "shelf-b.txt");
            File.WriteAllText(f1, "a");
            File.WriteAllText(f2, "b");

            h.Shelf.AddPaths([f1]);
            Assert.Equal(1, h.Shelf.Count);

            h.PrivacyVm.RequestClearShelfConfirmationCommand.Execute(null);
            h.Shelf.RemoveItemCommand.Execute(h.Shelf.Items[0]);
            h.Shelf.AddPaths([f2]);
            Assert.Equal(1, h.Shelf.Count);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("File Shelf updated", h.PrivacyVm.ConfirmationTitle);
            Assert.Equal(1, h.Shelf.Count);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.Equal(0, h.Shelf.Count);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task PrivacyConfirmation_ScenarioCAndD_NotesSameCountAutosavedAndRedrafted_TriggersReconfirmation()
    {
        var h = CreatePrivacyHarness();
        try
        {
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Initial note v1";
            Assert.True(await h.Notes.FlushPendingSaveAsync());

            // Scenario C: modify existing note and autosave (count=1, HasUnsavedNotesDraft=false)
            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            h.Notes.EditorText = "Modified note v2";
            Assert.True(await h.Notes.FlushPendingSaveAsync());
            Assert.False(h.DataSvc.HasUnsavedNotesDraft);
            Assert.Single(h.Notes.GetNotesSnapshot());

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Quick Notes changed", h.PrivacyVm.ConfirmationTitle);
            Assert.Single(h.Notes.GetNotesSnapshot());

            // Scenario D: already has unsaved draft, then modified again before confirming
            h.Notes.EditorText = "Unsaved draft v3";
            h.PrivacyVm.RequestDeleteNotesConfirmationCommand.Execute(null);
            h.Notes.EditorText = "Unsaved draft v4";

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Quick Notes changed", h.PrivacyVm.ConfirmationTitle);

            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.Empty(h.Notes.GetNotesSnapshot());
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task PrivacyConfirmation_HarmlessTimerTick_DoesNotTriggerReconfirmation()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var h = CreatePrivacyHarness(timeProvider: clock);
        try
        {
            await h.Timer.InitializeAsync();
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            Assert.Equal("25:00", h.Timer.TimeRemainingText);

            h.PrivacyVm.RequestResetTimerConfirmationCommand.Execute(null);
            Assert.True(h.PrivacyVm.HasPendingConfirmation);

            // Advance controlled timer clock: remaining time changes, same session remains active
            clock.Advance(TimeSpan.FromSeconds(5));
            h.Timer.RefreshVisualTick();
            Assert.Equal("24:55", h.Timer.TimeRemainingText);
            Assert.True(h.DataSvc.IsTimerActive);

            // Harmless tick does not request renewed confirmation
            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.False(h.DataSvc.IsTimerActive);

            // Material session change (idle -> active) after opening confirmation DOES require renewed confirmation
            h.PrivacyVm.RequestResetTimerConfirmationCommand.Execute(null);
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.True(h.PrivacyVm.HasPendingConfirmation);
            Assert.Contains("Focus Timer is now active", h.PrivacyVm.ConfirmationTitle);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public async Task SettingsSearch_SelectingAllResults_NavigatesWithoutTriggeringSideEffects()
    {
        var h = CreatePrivacyHarness();
        try
        {
            await h.SettingsService.LoadAsync();
            await h.Notes.InitializeAsync();
            h.Notes.CreateNoteCommand.Execute(null);
            h.Notes.EditorText = "Synthetic note";
            await h.Notes.FlushPendingSaveAsync();

            using var vm = new SettingsViewModel(
                h.SettingsService,
                debounceDelay: TimeSpan.FromMilliseconds(15),
                uiDispatch: a => a(),
                startupService: h.StartupSvc,
                windowService: new StubWindowService(),
                shortcutRegistrationService: h.ShortcutSvc,
                dataManagementService: h.DataSvc,
                clipboardViewModel: h.Clipboard);

            var navigatedEvents = new List<SettingsSearchNavigationEventArgs>();
            vm.SearchNavigated += (_, e) => navigatedEvents.Add(e);

            Assert.NotEmpty(SettingsSearchCatalog.Items);
            foreach (var item in SettingsSearchCatalog.Items)
            {
                vm.SearchText = item.Title;
                var match = Assert.Single(vm.SearchResults, r => r.Id == item.Id);
                vm.OpenSearchResult(match);

                Assert.Equal(item.Section, vm.SelectedSection);
                Assert.Equal(item.Id, vm.HighlightedSettingId);
                Assert.Contains(navigatedEvents, e => e.Item.Id == item.Id);
            }

            Assert.Empty(SettingsSearchCatalog.Search("   "));
            Assert.Empty(SettingsSearchCatalog.Search("!@#$%^&*()_+-=[]{}|;':,./<>?"));
            Assert.Empty(SettingsSearchCatalog.Search(new string('z', 512)));

            // Verify zero side effects across all instrumented services
            Assert.Equal(0, h.StartupSvc.SetEnabledCalls);
            Assert.Equal(0, h.ShortcutSvc.ApplyBindingCalls);
            Assert.Equal(0, h.ShortcutSvc.ApplyAllCalls);
            Assert.Equal(0, h.ClipboardSvc.StartMonitoringCalls);
            Assert.Equal(0, h.FileDialogSvc.PromptSaveFileCalls);
            Assert.Equal(0, h.FileDialogSvc.WriteCalls);
            Assert.False(h.PrivacyVm.HasDiagnosticReport);
            Assert.Single(h.Notes.GetNotesSnapshot());
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    private static void PumpAppDispatcher()
    {
        if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d)
        {
            d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private sealed record PrivacyHarness(
        string RootDir,
        MoxiSettingsService SettingsService,
        ClipboardViewModel Clipboard,
        ShelfViewModel Shelf,
        NotesViewModel Notes,
        TimerViewModel Timer,
        StubClipboardService ClipboardSvc,
        StubStartupService StartupSvc,
        StubShortcutService ShortcutSvc,
        StubFileDialogService FileDialogSvc,
        DataManagementService DataSvc,
        PrivacySettingsViewModel PrivacyVm);

    private static PrivacyHarness CreatePrivacyHarness(
        ControlledSettingsStore? store = null,
        TimeProvider? timeProvider = null)
    {
        var root = Path.Combine(Path.GetTempPath(), $"moxi-12f7-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var settingsPath = Path.Combine(root, "settings.json");
        var notesPath = Path.Combine(root, "notes", "notes.dat");
        var timerPath = Path.Combine(root, "timer.json");

        var settingsService = new MoxiSettingsService(store ?? new ControlledSettingsStore(new MoxiSettings()));
        var clipSvc = new StubClipboardService();
        var clipVm = new ClipboardViewModel(clipSvc, new ClipboardHistory());
        var shelfVm = new ShelfViewModel(new FileShelf(), new StubShellFileService());
        var notesVm = new NotesViewModel(new NoteBook(), new WindowsNoteStore(notesPath), autosaveDebounceMs: 40);
        var timerVm = new TimerViewModel(new FocusTimerEngine(timeProvider), new WindowsFocusTimerStore(timerPath), timeProvider);
        var startupSvc = new StubStartupService();
        var shortcutSvc = new StubShortcutService();
        var fileDialogSvc = new StubFileDialogService();
        var dataSvc = new DataManagementService(
            settingsService, clipVm, shelfVm, notesVm, timerVm,
            new StubEnvProvider(), fileDialogSvc, clipSvc,
            startupSvc, shortcutSvc, settingsPath, notesPath, timerPath, root);
        var privacyVm = new PrivacySettingsViewModel(dataSvc, clipVm, uiDispatch: a => a());

        return new PrivacyHarness(root, settingsService, clipVm, shelfVm, notesVm, timerVm, clipSvc, startupSvc, shortcutSvc, fileDialogSvc, dataSvc, privacyVm);
    }

    private static void CleanupPrivacyHarness(PrivacyHarness h)
    {
        h.PrivacyVm.Dispose();
        h.Notes.Dispose();
        h.Timer.Dispose();
        h.SettingsService.Dispose();
        try { Directory.Delete(h.RootDir, recursive: true); } catch { }
    }

    private sealed class ControlledSettingsStore(MoxiSettings initial) : ISettingsStore
    {
        private MoxiSettings _s = initial;
        public bool FailSaves { get; set; }
        public TaskCompletionSource? DelayNextSave { get; set; }
        public TaskCompletionSource? OnSaveEntered { get; set; }
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public async Task SaveAsync(MoxiSettings settings, CancellationToken ct = default)
        {
            OnSaveEntered?.TrySetResult();
            if (DelayNextSave is { } gate)
            {
                DelayNextSave = null;
                await gate.Task.ConfigureAwait(false);
            }
            if (FailSaves)
            {
                throw new IOException("Simulated save failure");
            }
            _s = settings;
        }
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() =>
        [
            new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0),
            new(@"\\.\DISPLAY2", false, 2560, 1440, 1.25, 1.25, 1920, 0),
        ];
        public bool ShouldReduceMotion() => false;
    }

    private sealed class StubStartupService : IStartupService
    {
        public int SetEnabledCalls { get; private set; }
        public bool LastEnabled { get; private set; }
        public StartupRegistrationResult GetState() => new(true, LastEnabled ? StartupRegistrationState.Enabled : StartupRegistrationState.Disabled, LastEnabled ? "On." : "Off.");
        public StartupRegistrationResult SetEnabled(bool enabled)
        {
            SetEnabledCalls++;
            LastEnabled = enabled;
            return GetState();
        }
    }

    private sealed class StubShortcutService : IShortcutRegistrationService
    {
        public event EventHandler<ShortcutAction>? ShortcutPressed { add { } remove { } }
        public int ApplyBindingCalls { get; private set; }
        public int ApplyAllCalls { get; private set; }
        public ShortcutSettings? LastAppliedAll { get; private set; }
        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses { get; } = new Dictionary<ShortcutAction, ShortcutRegistrationStatus>();
        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding)
        {
            ApplyBindingCalls++;
            return new(binding.Action, true, binding.IsAssigned, binding.Gesture, binding.Gesture, 0, null);
        }
        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings)
        {
            ApplyAllCalls++;
            LastAppliedAll = settings;
            return settings.Bindings.Select(b => new ShortcutRegistrationStatus(b.Action, true, b.IsAssigned, b.Gesture, b.Gesture, 0, null)).ToArray();
        }
        public string GetDisplayGesture(ShortcutAction action) => string.Empty;
        public void Dispose() { }
    }

    private sealed class StubClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;
        public int StartMonitoringCalls { get; private set; }
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public bool StartMonitoring() { StartMonitoringCalls++; IsMonitoring = true; return true; }
        public void StopMonitoring() { IsMonitoring = false; IsPaused = false; }
        public void SetPaused(bool paused) => IsPaused = paused;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public bool TrySetText(string text) => true;
        public void SimulateCapture(string text) => TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, false, true));
        public void Dispose() { }
    }

    private sealed class StubShellFileService : IShellFileService
    {
        public ShellPathMetadata InspectPath(string path) => new(path, Path.GetFileName(path), "Files", false, 1024, ShelfItemStatus.Available, ShelfUnavailableReason.None);
        public bool RevealInExplorer(string path) => true;
    }

    private sealed class StubEnvProvider : IDiagnosticEnvironmentProvider
    {
        public string AppVersion => "0.1.0-dev";
        public string BuildConfiguration => "Release";
        public string WindowsVersion => "Windows 11 24H2";
        public string OsArchitecture => "X64";
        public string ProcessArchitecture => "X64";
        public string DotNetVersion => "10.0.0";
        public (double WorkingSetMb, double PrivateMemoryMb, int HandleCount, int ThreadCount) GetProcessMetrics() => (128.0, 72.0, 420, 18);
    }

    private sealed class StubFileDialogService : IDataFileDialogService
    {
        public int PromptSaveFileCalls { get; private set; }
        public int WriteCalls { get; private set; }
        public Task<string?> PromptSaveFileAsync(string defaultFileName, string filter, string title)
        {
            PromptSaveFileCalls++;
            return Task.FromResult<string?>(null);
        }
        public Task WriteUtf8AtomicAsync(string path, string content, CancellationToken ct = default)
        {
            WriteCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class ManualTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _now = startUtc;
        private long _timestampTicks = startUtc.UtcTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => _timestampTicks;
        public void Advance(TimeSpan delta)
        {
            _now = _now.Add(delta);
            _timestampTicks += delta.Ticks;
        }
    }
}
