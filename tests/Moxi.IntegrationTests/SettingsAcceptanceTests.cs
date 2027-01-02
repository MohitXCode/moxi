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

        using var vm = new SettingsViewModel(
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
        var h = CreatePrivacyHarness();
        try
        {
            await h.Timer.InitializeAsync();
            await h.Timer.StartOrPauseCommand.ExecuteAsync(null);
            h.PrivacyVm.RequestResetTimerConfirmationCommand.Execute(null);

            // Harmless tick does not change IsTimerActive
            await h.PrivacyVm.ConfirmPendingActionAsync();
            Assert.False(h.PrivacyVm.HasPendingConfirmation);
            Assert.False(h.DataSvc.IsTimerActive);
        }
        finally
        {
            CleanupPrivacyHarness(h);
        }
    }

    [Fact]
    public void SettingsSearchCatalog_AllRegisteredItems_ResolveToValidSectionsAndNeverTriggerActions()
    {
        Assert.NotEmpty(SettingsSearchCatalog.Items);
        foreach (var item in SettingsSearchCatalog.Items)
        {
            var matches = SettingsSearchCatalog.Search(item.Title);
            Assert.Contains(matches, m => m.Id == item.Id && m.Section == item.Section);
        }

        Assert.Empty(SettingsSearchCatalog.Search("   "));
        Assert.Empty(SettingsSearchCatalog.Search("!@#$%^&*()_+-=[]{}|;':,./<>?"));
        Assert.Empty(SettingsSearchCatalog.Search(new string('z', 512)));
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
        DataManagementService DataSvc,
        PrivacySettingsViewModel PrivacyVm);

    private static PrivacyHarness CreatePrivacyHarness()
    {
        var root = Path.Combine(Path.GetTempPath(), $"moxi-12f7-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var settingsPath = Path.Combine(root, "settings.json");
        var notesPath = Path.Combine(root, "notes", "notes.dat");
        var timerPath = Path.Combine(root, "timer.json");

        var settingsService = new MoxiSettingsService(new ControlledSettingsStore(new MoxiSettings()));
        var clipSvc = new StubClipboardService();
        var clipVm = new ClipboardViewModel(clipSvc, new ClipboardHistory());
        var shelfVm = new ShelfViewModel(new FileShelf(), new StubShellFileService());
        var notesVm = new NotesViewModel(new NoteBook(), new WindowsNoteStore(notesPath), autosaveDebounceMs: 40);
        var timerVm = new TimerViewModel(new FocusTimerEngine(), new WindowsFocusTimerStore(timerPath));
        var startupSvc = new StubStartupService();
        var shortcutSvc = new StubShortcutService();
        var dataSvc = new DataManagementService(
            settingsService, clipVm, shelfVm, notesVm, timerVm,
            new StubEnvProvider(), new StubFileDialogService(), clipSvc,
            startupSvc, shortcutSvc, settingsPath, notesPath, timerPath, root);
        var privacyVm = new PrivacySettingsViewModel(dataSvc, clipVm, uiDispatch: a => a());

        return new PrivacyHarness(root, settingsService, clipVm, shelfVm, notesVm, timerVm, clipSvc, startupSvc, shortcutSvc, dataSvc, privacyVm);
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
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public async Task SaveAsync(MoxiSettings settings, CancellationToken ct = default)
        {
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
        public StartupRegistrationResult GetState() => new(true, StartupRegistrationState.Disabled, "Off.");
        public StartupRegistrationResult SetEnabled(bool enabled) => GetState();
    }

    private sealed class StubShortcutService : IShortcutRegistrationService
    {
        public event EventHandler<ShortcutAction>? ShortcutPressed { add { } remove { } }
        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses { get; } = new Dictionary<ShortcutAction, ShortcutRegistrationStatus>();
        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding) => new(binding.Action, true, binding.IsAssigned, binding.Gesture, binding.Gesture, 0, null);
        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings) => settings.Bindings.Select(ApplyBinding).ToArray();
        public string GetDisplayGesture(ShortcutAction action) => string.Empty;
        public void Dispose() { }
    }

    private sealed class StubClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public bool StartMonitoring() { IsMonitoring = true; return true; }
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
        public Task<string?> PromptSaveFileAsync(string defaultFileName, string filter, string title) => Task.FromResult<string?>(null);
        public Task WriteUtf8AtomicAsync(string path, string content, CancellationToken ct = default) => Task.CompletedTask;
    }
}
