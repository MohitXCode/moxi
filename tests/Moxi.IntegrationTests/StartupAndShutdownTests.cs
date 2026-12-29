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

    [Fact]
    public void ShutdownDuringPendingSettingsLoad_WithCancellationAwareStore_CancelsCleanlyAndPreventsServiceResurrection()
    {
        RunWithExceptionCapture(unhandled =>
        {
            var settingsStore = new CancellableSettingsStore();
            var noteStore = new CancellableNoteStore(completeImmediately: true);
            var timerStore = new CancellableTimerStore(completeImmediately: true);
            var mediaService = new CancellableMediaService(completeImmediately: true);

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                settingsStore,
                noteStore: noteStore,
                timerStore: timerStore,
                mediaService: mediaService);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            var initTask = mainWin.EnsureInitializedAsync();
            WpfTestSync.AwaitOnDispatcher(settingsStore.LoadStarted);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);

            WpfTestSync.AwaitOnDispatcher(initTask);
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(initTask.IsCompletedSuccessfully);
            Assert.Equal(0, noteStore.LoadCount);
            Assert.Equal(0, timerStore.LoadCount);
            Assert.Equal(0, mediaService.InitializeCount);
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void ShutdownDuringVisibleLoadedStartup_WithCancellationAwareNoteStore_DoesNotThrowDispatcherException()
    {
        RunWithExceptionCapture(unhandled =>
        {
            var settingsStore = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Behavior = new BehaviorSettings { StartHiddenInTray = false },
            });
            var noteStore = new CancellableNoteStore();
            var timerStore = new CancellableTimerStore(completeImmediately: true);
            var mediaService = new CancellableMediaService(completeImmediately: true);

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                settingsStore,
                noteStore: noteStore,
                timerStore: timerStore,
                mediaService: mediaService);

            // Exercise the real WPF Loaded event path (async void OnWindowLoaded -> EnsureInitializedAsync).
            mainWin.Show();
            WpfTestSync.AwaitOnDispatcher(noteStore.LoadStarted);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);

            WpfTestSync.AwaitOnDispatcher(mainWin.EnsureInitializedAsync());
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.Equal(1, noteStore.LoadCount);
            Assert.Equal(0, timerStore.LoadCount);
            Assert.Equal(0, mediaService.InitializeCount);
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void ShutdownDuringHiddenStartup_WithCancellationAwareTimerStore_CancelsCleanlyWithoutUnobservedExceptions()
    {
        RunWithExceptionCapture(unhandled =>
        {
            var settingsStore = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Behavior = new BehaviorSettings { StartHiddenInTray = true },
            });
            var settingsSvc = new MoxiSettingsService(settingsStore);
            _ = WpfTestSync.AwaitOnDispatcher(settingsSvc.EnsureLoadedAsync());

            var noteStore = new CancellableNoteStore(completeImmediately: true);
            var timerStore = new CancellableTimerStore();
            var mediaService = new CancellableMediaService(completeImmediately: true);

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                settingsStore,
                settingsSvc,
                noteStore: noteStore,
                timerStore: timerStore,
                mediaService: mediaService);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            Task? hiddenTask = null;
            _ = mainWin.Dispatcher.InvokeAsync(
                () => hiddenTask = Moxi.App.Program.InitializeHiddenStartupAsync(mainWin),
                System.Windows.Threading.DispatcherPriority.Normal);

            WpfTestSync.AwaitOnDispatcher(timerStore.LoadStarted);
            Assert.False(mainWin.IsVisible);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);

            Assert.NotNull(hiddenTask);
            WpfTestSync.AwaitOnDispatcher(hiddenTask!);
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(hiddenTask!.IsCompletedSuccessfully);
            Assert.Equal(1, noteStore.LoadCount);
            Assert.Equal(1, timerStore.LoadCount);
            Assert.Equal(0, mediaService.InitializeCount);
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void ShutdownDuringPendingMediaInit_WithCancellationAwareService_CancelsCleanly()
    {
        RunWithExceptionCapture(unhandled =>
        {
            var settingsStore = new WorkerThreadSettingsStore(new MoxiSettings());
            var mediaService = new CancellableMediaService();

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                settingsStore,
                mediaService: mediaService);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            var initTask = mainWin.EnsureInitializedAsync();
            WpfTestSync.AwaitOnDispatcher(mediaService.InitializeStarted);

            var exited = WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false));
            Assert.True(exited);

            WpfTestSync.AwaitOnDispatcher(initTask);
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(initTask.IsCompletedSuccessfully);
            Assert.Equal(1, mediaService.InitializeCount);
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void ShutdownBeforeInitialization_AndImmediatelyAfterNoteLoadCompletes_PreventsSubsequentServiceStart()
    {
        RunWithExceptionCapture(unhandled =>
        {
            // 1. Shutdown before EnsureInitializedAsync is ever called.
            var settingsStore1 = new CancellableSettingsStore(completeImmediately: true);
            var (win1, _, _, _, _, _) = CreateMainWindowHarness(settingsStore1);
            _ = new WindowInteropHelper(win1).EnsureHandle();
            Assert.True(WpfTestSync.AwaitOnDispatcher(win1.ExitApplicationCoreAsync(shutdownApplication: false)));
            WpfTestSync.AwaitOnDispatcher(win1.EnsureInitializedAsync());
            Assert.Equal(0, settingsStore1.LoadCount);

            // 2. Shutdown right as Notes load completes with a result (before Timer starts).
            var noteGate = new TaskCompletionSource<NoteLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var noteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var noteStore = new GatedNoteStore(noteGate.Task, noteStarted);
            var timerStore = new CancellableTimerStore(completeImmediately: true);
            var mediaService = new CancellableMediaService(completeImmediately: true);
            var (win2, _, _, _, _, _) = CreateMainWindowHarness(
                new WorkerThreadSettingsStore(new MoxiSettings()),
                noteStore: noteStore,
                timerStore: timerStore,
                mediaService: mediaService);
            _ = new WindowInteropHelper(win2).EnsureHandle();

            var initTask = win2.EnsureInitializedAsync();
            WpfTestSync.AwaitOnDispatcher(noteStarted.Task);

            Assert.True(WpfTestSync.AwaitOnDispatcher(win2.ExitApplicationCoreAsync(shutdownApplication: false)));
            noteGate.SetResult(new NoteLoadResult([], false, null));
            WpfTestSync.AwaitOnDispatcher(initTask);
            WpfTestSync.FlushDispatcher(win2.Dispatcher);

            Assert.Equal(0, timerStore.LoadCount);
            Assert.Equal(0, mediaService.InitializeCount);
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void UnrelatedOperationCanceledException_PropagatesAndAllowsSubsequentRetry()
    {
        RunWithExceptionCapture(unhandled =>
        {
            using var unrelatedCts = new CancellationTokenSource();
            unrelatedCts.Cancel();

            var noteStore = new ScriptedNoteStore(
                () => Task.FromException<NoteLoadResult>(new OperationCanceledException(unrelatedCts.Token)),
                () => Task.FromResult(new NoteLoadResult([], false, null)));

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                new WorkerThreadSettingsStore(new MoxiSettings
                {
                    Behavior = new BehaviorSettings { StartHiddenInTray = true },
                }),
                noteStore: noteStore);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            var firstTask = mainWin.EnsureInitializedAsync();
            Assert.ThrowsAny<OperationCanceledException>(() => WpfTestSync.AwaitOnDispatcher(firstTask));

            // Subsequent call must retry instead of returning a permanently dead canceled task.
            var retryTask = mainWin.EnsureInitializedAsync();
            Assert.NotSame(firstTask, retryTask);
            WpfTestSync.AwaitOnDispatcher(retryTask);
            Assert.True(retryTask.IsCompletedSuccessfully);
            Assert.Equal(2, noteStore.LoadCount);

            Assert.True(WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false)));
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void GenuineStartupException_DuringHiddenStartup_FallsBackToVisibleWindowAndAllowsRetry()
    {
        RunWithExceptionCapture(unhandled =>
        {
            var noteStore = new ScriptedNoteStore(
                () => Task.FromException<NoteLoadResult>(new InvalidOperationException("Simulated store failure")),
                () => Task.FromResult(new NoteLoadResult([], false, null)));

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                new WorkerThreadSettingsStore(new MoxiSettings
                {
                    Behavior = new BehaviorSettings { StartHiddenInTray = true },
                }),
                noteStore: noteStore);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            // Hidden startup catches unexpected failure, falls back to Show(), which triggers Loaded -> retry.
            WpfTestSync.AwaitOnDispatcher(Moxi.App.Program.InitializeHiddenStartupAsync(mainWin));
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(mainWin.IsVisible);
            Assert.Equal(2, noteStore.LoadCount);
            Assert.True(mainWin.EnsureInitializedAsync().IsCompletedSuccessfully);

            Assert.True(WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false)));
            Assert.Empty(unhandled);
        });
    }

    [Fact]
    public void HiddenStartup_RestoreVisibilityAndExit_DoesNotReinitializeServices()
    {
        RunWithExceptionCapture(unhandled =>
        {
            var settingsStore = new CancellableSettingsStore(completeImmediately: true);
            var settingsSvc = new MoxiSettingsService(settingsStore);
            var noteStore = new CancellableNoteStore(completeImmediately: true);
            var timerStore = new CancellableTimerStore(completeImmediately: true);
            var mediaService = new CancellableMediaService(completeImmediately: true);

            // Seed StartHiddenInTray=true via WorkerThreadSettingsStore so initial settings load returns hidden.
            var hiddenStore = new WorkerThreadSettingsStore(new MoxiSettings
            {
                Behavior = new BehaviorSettings { StartHiddenInTray = true },
            });
            settingsSvc = new MoxiSettingsService(hiddenStore);
            _ = WpfTestSync.AwaitOnDispatcher(settingsSvc.EnsureLoadedAsync());

            var (mainWin, _, _, _, _, _) = CreateMainWindowHarness(
                hiddenStore,
                settingsSvc,
                noteStore: noteStore,
                timerStore: timerStore,
                mediaService: mediaService);
            _ = new WindowInteropHelper(mainWin).EnsureHandle();

            WpfTestSync.AwaitOnDispatcher(Moxi.App.Program.InitializeHiddenStartupAsync(mainWin));
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.False(mainWin.IsVisible);
            Assert.Equal(1, hiddenStore.LoadCount);
            Assert.Equal(1, noteStore.LoadCount);
            Assert.Equal(1, timerStore.LoadCount);
            Assert.Equal(1, mediaService.InitializeCount);

            // Restore visibility (triggers Loaded -> EnsureInitializedAsync).
            mainWin.Show();
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);

            Assert.True(mainWin.IsVisible);
            Assert.Equal(1, hiddenStore.LoadCount);
            Assert.Equal(1, noteStore.LoadCount);
            Assert.Equal(1, timerStore.LoadCount);
            Assert.Equal(1, mediaService.InitializeCount);

            Assert.True(WpfTestSync.AwaitOnDispatcher(mainWin.ExitApplicationCoreAsync(shutdownApplication: false)));
            WpfTestSync.FlushDispatcher(mainWin.Dispatcher);
            Assert.Empty(unhandled);
        });
    }

    private static void RunWithExceptionCapture(Action<List<Exception>> body)
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var captured = new List<Exception>();

            void OnDispatcherUnhandled(object sender, System.Windows.Threading.DispatcherUnhandledExceptionEventArgs e)
            {
                captured.Add(e.Exception);
                e.Handled = true;
            }

            void OnUnobservedTask(object? sender, UnobservedTaskExceptionEventArgs e)
            {
                captured.Add(e.Exception);
                e.SetObserved();
            }

            dispatcher.UnhandledException += OnDispatcherUnhandled;
            TaskScheduler.UnobservedTaskException += OnUnobservedTask;
            try
            {
                body(captured);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            finally
            {
                dispatcher.UnhandledException -= OnDispatcherUnhandled;
                TaskScheduler.UnobservedTaskException -= OnUnobservedTask;
            }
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
            INoteStore? noteStore = null,
            IFocusTimerStore? timerStore = null,
            IMediaSessionService? mediaService = null)
    {
        var settingsSvc = existingSettingsSvc ?? new MoxiSettingsService(store);
        var winSvc = new StubWindowService();
        var themeSvc = new ThemeService();
        var sm = new NotchStateMachine();
        var vm = new NotchViewModel(
            sm, winSvc, settingsSvc,
            new MediaViewModel(mediaService ?? new StubMediaService()),
            new ClipboardViewModel(new StubClipboardService(), new ClipboardHistory()),
            new ShelfViewModel(new FileShelf(), new StubShellService()),
            new NotesViewModel(new NoteBook(), noteStore ?? new StubNoteStore()),
            new TimerViewModel(new FocusTimerEngine(), timerStore ?? new StubTimerStore()),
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

    private sealed class GatedNoteStore(Task<NoteLoadResult> loadTask, TaskCompletionSource? started = null) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            started?.TrySetResult();
            return loadTask;
        }

        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CancellableSettingsStore(bool completeImmediately = false) : ISettingsStore
    {
        private readonly TaskCompletionSource _loadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _loadCount;

        public Task LoadStarted => _loadStarted.Task;
        public int LoadCount => Volatile.Read(ref _loadCount);

        public async Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            _loadStarted.TrySetResult();
            if (completeImmediately)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new MoxiSettings();
            }

            var tcs = new TaskCompletionSource<MoxiSettings>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task.ConfigureAwait(false);
        }

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CancellableNoteStore(bool completeImmediately = false) : INoteStore
    {
        private readonly TaskCompletionSource _loadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _loadCount;

        public Task LoadStarted => _loadStarted.Task;
        public int LoadCount => Volatile.Read(ref _loadCount);

        public async Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            _loadStarted.TrySetResult();
            if (completeImmediately)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new NoteLoadResult([], false, null);
            }

            var tcs = new TaskCompletionSource<NoteLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task.ConfigureAwait(false);
        }

        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CancellableTimerStore(bool completeImmediately = false) : IFocusTimerStore
    {
        private readonly TaskCompletionSource _loadStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _loadCount;

        public Task LoadStarted => _loadStarted.Task;
        public int LoadCount => Volatile.Read(ref _loadCount);

        public async Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _loadCount);
            _loadStarted.TrySetResult();
            if (completeImmediately)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return new FocusTimerLoadResult(null, false, null);
            }

            var tcs = new TaskCompletionSource<FocusTimerLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return await tcs.Task.ConfigureAwait(false);
        }

        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CancellableMediaService(bool completeImmediately = false) : IMediaSessionService
    {
        private readonly TaskCompletionSource _initializeStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _initializeCount;

        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged { add { } remove { } }
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged { add { } remove { } }
        public MediaSessionSnapshot CurrentSnapshot => MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions => [];
        public Task InitializeStarted => _initializeStarted.Task;
        public int InitializeCount => Volatile.Read(ref _initializeCount);

        public async Task InitializeAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _initializeCount);
            _initializeStarted.TrySetResult();
            if (completeImmediately)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reg = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            await tcs.Task.ConfigureAwait(false);
        }

        public Task TogglePlayPauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipNextAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipPreviousAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class ScriptedNoteStore(params Func<Task<NoteLoadResult>>[] handlers) : INoteStore
    {
        private int _loadCount;

        public int LoadCount => Volatile.Read(ref _loadCount);

        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default)
        {
            var idx = Interlocked.Increment(ref _loadCount) - 1;
            var handler = handlers[Math.Min(idx, handlers.Length - 1)];
            return handler();
        }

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
