using System.Windows.Interop;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.Views;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Monitoring;
using Moxi.Core.Notch;
using Moxi.Core.Notes;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Timer;
using Moxi.Core.Widgets;
using Moxi.Platform.Windows;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class StartupAndShutdownTests
{
    [Fact]
    public void AsyncSettingsLoad_AfterMainWindowConstruction_DoesNotThrowCrossThreadException()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Theme = "Light",
                Appearance = new AppearanceSettings
                {
                    NotchBackgroundHex = "#1E293B",
                    NotchBackgroundOpacity = 0.85,
                    AccentColorHex = "#3B82F6",
                },
                Behavior = new BehaviorSettings { StartHiddenInTray = true },
            });

            var (mainWin, settingsSvc, themeSvc, vm, _, _) = CreateMainWindowHarness(store);

            // Simulate Program.cs calling LoadAsync after MainWindow was already constructed,
            // where the store resumes on a ThreadPool worker thread.
            var loaded = WpfTestSync.AwaitOnDispatcher(settingsSvc.LoadAsync());
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(loaded.Behavior.StartHiddenInTray);
            Assert.False(themeSvc.IsEffectiveDarkTheme);
            Assert.Equal("#1E293B", vm.CurrentSettings.Appearance.NotchBackgroundHex);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);
        });
    }

    [Fact]
    public void EarlyLoadBeforeMainWindow_WithConcurrentEnsureInitializedAsync_ReadsOnceAndInitializesOnce()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Behavior = new BehaviorSettings { StartHiddenInTray = true },
            });
            var settingsSvc = new MoxiSettingsService(store);

            var initial = WpfTestSync.AwaitOnDispatcher(settingsSvc.EnsureLoadedAsync());
            Assert.True(initial.Behavior.StartHiddenInTray);
            Assert.Equal(1, store.LoadCount);

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(store, settingsSvc);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            var t1 = mainWin.EnsureInitializedAsync();
            var t2 = mainWin.EnsureInitializedAsync();
            Assert.Same(t1, t2);
            WpfTestSync.AwaitOnDispatcher(Task.WhenAll(t1, t2));
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            // EnsureInitializedAsync must reuse the already-loaded snapshot without a second disk read.
            Assert.Equal(1, store.LoadCount);
            Assert.False(mainWin.IsVisible);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);
        });
    }

    [Fact]
    public void RapidBackgroundSettingsUpdates_ConvergeToLatestSnapshot()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new WorkerThreadSettingsStore(new MoxiSettings());
            var (mainWin, settingsSvc, _, vm, _, _) = CreateMainWindowHarness(store);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();
            WpfTestSync.AwaitOnDispatcher(mainWin.EnsureInitializedAsync());

            var updates = Task.Run(async () =>
            {
                await settingsSvc.UpdateAsync(s => s with { HoverDelayMs = 150 });
                await settingsSvc.UpdateAsync(s => s with { HoverDelayMs = 420 });
            });

            WpfTestSync.AwaitOnDispatcher(updates);
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.Equal(420, vm.HoverDelayMs);
            Assert.Equal(420, vm.CurrentSettings.HoverDelayMs);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);
        });
    }

    [Fact]
    public void SettingsAndThemeCallbacks_AfterMainWindowExit_DoNotThrow()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new WorkerThreadSettingsStore(new MoxiSettings());
            var (mainWin, settingsSvc, themeSvc, _, _, _) = CreateMainWindowHarness(store);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();
            WpfTestSync.AwaitOnDispatcher(mainWin.EnsureInitializedAsync());

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);

            // Background settings update and theme apply after window close must not throw.
            var bgUpdate = Task.Run(() => settingsSvc.UpdateAsync(s => s with { Theme = "Light", HoverDelayMs = 250 }));
            WpfTestSync.AwaitOnDispatcher(bgUpdate);
            themeSvc.Apply(new MoxiSettings { Theme = "Dark" });
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);
        });
    }

    [Fact]
    public void ShutdownDuringPendingInitialization_CancelsAndPreventsServiceResurrection()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var noteGate = new TaskCompletionSource<NoteLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gatedNoteStore = new GatedNoteStore(noteGate.Task);
            var store = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Behavior = new BehaviorSettings { StartHiddenInTray = true },
            });

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(store, noteStore: gatedNoteStore);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            // Start initialization and pause mid-flight at Notes.InitializeAsync.
            var initTask = mainWin.EnsureInitializedAsync();
            Assert.False(initTask.IsCompleted);

            // Initiate shutdown while initialization is still pending.
            var exitTask = mainWin.ExitApplicationCoreAsync(shutdownApplication: false);
            var exited = WpfTestSync.AwaitOnDispatcher(exitTask);
            Assert.True(exited);

            // Release the pending note load after shutdown completed; init must bail out cleanly.
            noteGate.SetResult(new NoteLoadResult([], false, null));
            WpfTestSync.AwaitOnDispatcher(initTask);
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);
        });
    }

    [Fact]
    public void NormalStartup_WithNonDefaultSettings_AppliesThemeAndWidgetLayout()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var customWidgets = WidgetLayoutValidator.Normalize(new WidgetLayoutSettings
            {
                AutoShowActiveMedia = false,
                DefaultWidgetId = WidgetLayoutSettings.TimerWidgetId,
            });
            var store = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Theme = "Light",
                HoverDelayMs = 275,
                Appearance = new AppearanceSettings
                {
                    NotchBackgroundHex = "#1E293B",
                    NotchBackgroundOpacity = 0.9,
                    AccentColorHex = "#3B82F6",
                },
                Behavior = new BehaviorSettings { StartHiddenInTray = false },
                Widgets = customWidgets,
            });
            var settingsSvc = new MoxiSettingsService(store);
            _ = WpfTestSync.AwaitOnDispatcher(settingsSvc.EnsureLoadedAsync());

            var (mainWin, _, themeSvc, vm, _, _) = CreateMainWindowHarness(store, settingsSvc);
            mainWin.Show();
            WpfTestSync.AwaitOnDispatcher(mainWin.EnsureInitializedAsync());
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(mainWin.IsVisible);
            Assert.False(themeSvc.IsEffectiveDarkTheme);
            Assert.Equal(275, vm.HoverDelayMs);
            Assert.Equal(1, store.LoadCount);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);
        });
    }

    private static (
        MainWindow Window,
        MoxiSettingsService SettingsService,
        ThemeService ThemeService,
        NotchViewModel ViewModel,
        TrayIconService TrayService,
        SettingsWindowService SettingsWindowService)
        CreateMainWindowHarness(
            ISettingsStore store,
            MoxiSettingsService? existingSettingsSvc = null,
            INoteStore? noteStore = null)
    {
        var settingsSvc = existingSettingsSvc ?? new MoxiSettingsService(store);
        var winSvc = new StubWindowService();
        var themeSvc = new ThemeService();
        var sm = new NotchStateMachine();
        var vm = new NotchViewModel(
            sm, winSvc, settingsSvc,
            new MediaViewModel(new StubMediaService()),
            new ClipboardViewModel(new StubClipboardService(), new ClipboardHistory()),
            new ShelfViewModel(new FileShelf(), new StubShellService()),
            new NotesViewModel(new NoteBook(), noteStore ?? new StubNoteStore()),
            new TimerViewModel(new FocusTimerEngine(), new StubTimerStore()),
            new CalendarViewModel(settingsSvc),
            new SystemMonitorViewModel(new StubMonitorProvider()));
        var swSvc = new SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
        var tray = new TrayIconService();
        var hk = new GlobalHotkeyService();
        var pw = new DisplayPowerMonitor();

        var mainWin = new MainWindow(vm, winSvc, tray, hk, pw, new StubClipboardService(), swSvc, themeSvc, settingsSvc);
        return (mainWin, settingsSvc, themeSvc, vm, tray, swSvc);
    }

    private sealed class WorkerThreadSettingsStore : ISettingsStore
    {
        private MoxiSettings _current;
        private int _loadCount;

        public WorkerThreadSettingsStore(MoxiSettings initial) => _current = initial;

        public int LoadCount => Volatile.Read(ref _loadCount);

        public async Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            await Task.Run(() => { }, cancellationToken).ConfigureAwait(false);
            return _current;
        }

        public async Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            await Task.Run(() => _current = settings, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class GatedNoteStore(Task<NoteLoadResult> loadTask) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) => loadTask;
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? ReducedMotionChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1, 1, 0, 0, 0, 0, 1920, 1032)];
        public bool ShouldReduceMotion() => false;
    }

    private sealed class StubMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged { add { } remove { } }
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged { add { } remove { } }
        public MediaSessionSnapshot CurrentSnapshot => MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions => [];
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task TogglePlayPauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipNextAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipPreviousAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class StubClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured { add { } remove { } }
        public bool IsMonitoring => false;
        public bool IsPaused => false;
        public bool StartMonitoring() => false;
        public void StopMonitoring() { }
        public void SetPaused(bool paused) { }
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public bool TrySetText(string text) => false;
        public void Dispose() { }
    }

    private sealed class StubShellService : IShellFileService
    {
        public ShellPathMetadata InspectPath(string path) => new(path, "stub", "stub", false, 0, ShelfItemStatus.Available, ShelfUnavailableReason.None);
        public bool RevealInExplorer(string path) => false;
    }

    private sealed class StubNoteStore : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new NoteLoadResult([], false, null));
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubTimerStore : IFocusTimerStore
    {
        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new FocusTimerLoadResult(null, false, null));
        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class StubMonitorProvider : ISystemMetricsProvider
    {
        public SystemMetricsSnapshot Sample() => new(default!, default!, default!, default!, default!, DateTimeOffset.UtcNow);
        public void ResetBaselines() { }
        public void Dispose() { }
    }
}
