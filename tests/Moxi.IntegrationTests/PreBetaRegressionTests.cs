using System.IO;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Monitoring;
using Moxi.Core.Notch;
using Moxi.Core.Notes;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Timer;
using Moxi.Platform.Windows.Notes;
using Moxi.Platform.Windows.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class PreBetaRegressionTests
{
    [Fact]
    public void AboutSettingsViewModel_ReportsMoxiAppVersion_EvenUnderTestHost()
    {
        var about = new AboutSettingsViewModel();
        Assert.Equal("0.1.0-dev", about.VersionText);
        Assert.Equal("Pre-Alpha", about.DevelopmentStatus);
    }

    [Fact]
    public async Task CrossFeature_MediaTimerNotesClipboard_RemainIndependentUnderConcurrentActivity()
    {
        var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
        var mediaSvc = new FakeMediaService();
        var clipSvc = new FakeClipboardService();
        var noteStore = new InMemoryNoteStore();
        var timerStore = new InMemoryTimerStore();
        var timerEngine = new FocusTimerEngine();
        var shellSvc = new FakeShellFileService();
        var monProvider = new FakeMetricsProvider();
        var winSvc = new FakeWindowService();

        using var mediaVm = new MediaViewModel(mediaSvc);
        using var clipVm = new ClipboardViewModel(clipSvc, new ClipboardHistory());
        using var shelfVm = new ShelfViewModel(new FileShelf(), shellSvc);
        using var notesVm = new NotesViewModel(new NoteBook(), noteStore);
        using var timerVm = new TimerViewModel(timerEngine, timerStore);
        var calVm = new CalendarViewModel(settingsSvc);
        using var monVm = new SystemMonitorViewModel(monProvider);
        var notchVm = new NotchViewModel(
            new NotchStateMachine(),
            winSvc,
            settingsSvc,
            mediaVm,
            clipVm,
            shelfVm,
            notesVm,
            timerVm,
            calVm,
            monVm);

        // Scenario 1: Active media + running timer + Quick Notes editing
        mediaSvc.Publish(new MediaSessionSnapshot(
            "s1",
            MediaPlaybackState.Playing,
            new MediaTrack("Track A", "Artist A", "Spotify", null, "#8B9CFF", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(20), DateTimeOffset.UtcNow),
            new MediaCapabilities(true, true, true, true)));
        timerVm.StartOrPauseCommand.Execute(null);
        Assert.True(timerVm.IsRunning);

        notesVm.CreateNoteCommand.Execute(null);
        notesVm.EditorText = "Draft preserved during media and timer updates";

        // Scenario 2: Clipboard search + incoming media update
        clipVm.EnableCommand.Execute(null);
        clipSvc.Emit("alpha-clip");
        clipSvc.Emit("beta-clip");
        clipVm.SearchQuery = "alpha";
        Assert.Single(clipVm.Entries);

        mediaSvc.Publish(new MediaSessionSnapshot(
            "s1",
            MediaPlaybackState.Playing,
            new MediaTrack("Track B", "Artist B", "Spotify", null, "#8B9CFF", TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(5), DateTimeOffset.UtcNow),
            new MediaCapabilities(true, true, true, true)));
        if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d)
        {
            d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        Assert.Equal("Track B", mediaVm.Title);
        Assert.Single(clipVm.Entries);
        Assert.Equal("Draft preserved during media and timer updates", notesVm.EditorText);

        // Scenario 17: Rapid widget switching while background services remain active
        foreach (var tab in new[]
        {
            NotchTab.Home, NotchTab.Media, NotchTab.Clipboard, NotchTab.Shelf,
            NotchTab.Notes, NotchTab.Timer, NotchTab.Calendar, NotchTab.Monitor, NotchTab.Home
        })
        {
            notchVm.ActiveTab = tab;
        }

        Assert.True(await notesVm.FlushPendingSaveAsync());
        Assert.Single(noteStore.SavedNotes);
        Assert.True(timerVm.IsRunning);
        Assert.True(mediaVm.HasActiveMedia);
    }

    [Fact]
    public async Task CrossFeature_ShutdownCoordination_PartialSuccessFailureRetryAndCancel()
    {
        // 1. Notes save fails -> immediate cancel before timer/settings
        var notesSaved = false;
        var timerFlushed = false;
        var timerCancelled = false;

        var res1 = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => true,
            flushNotesAsync: () => { notesSaved = true; return Task.FromResult(false); },
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => { timerFlushed = true; return Task.FromResult(true); },
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => timerCancelled = true);

        Assert.False(res1);
        Assert.True(notesSaved);
        Assert.False(timerFlushed);
        Assert.False(timerCancelled);

        // 2. Notes & Settings succeed, Timer fails -> Cancel invokes cancelTimerShutdown
        var notesFlushed = false;
        var settingsFlushed = false;
        timerCancelled = false;
        var res2 = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => !notesFlushed,
            flushNotesAsync: () => { notesFlushed = true; return Task.FromResult(true); },
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => Task.FromResult(false),
            promptTimerFailure: () => ShutdownFailureChoice.Cancel,
            cancelTimerShutdown: () => timerCancelled = true,
            flushSettingsAsync: () => { settingsFlushed = true; return Task.FromResult(true); },
            promptSettingsFailure: () => ShutdownFailureChoice.Cancel,
            hasUnsavedSettings: () => true);

        Assert.False(res2);
        Assert.True(settingsFlushed);
        Assert.True(timerCancelled);

        // 3. Timer fails once, user chooses Retry, second attempt succeeds -> graceful exit proceeds
        var timerAttempts = 0;
        var res3 = await ShutdownCoordinator.RunAsync(
            hasUnsavedNotes: () => false,
            flushNotesAsync: () => Task.FromResult(true),
            promptNotesFailure: () => ShutdownFailureChoice.Cancel,
            flushTimerAsync: () => Task.FromResult(++timerAttempts >= 2),
            promptTimerFailure: () => ShutdownFailureChoice.Retry,
            cancelTimerShutdown: () => { });

        Assert.True(res3);
        Assert.Equal(2, timerAttempts);
    }

    [Fact]
    public async Task FirstRunAndUpgrade_LegacySchemasAndUnknownFields_MigrateSafelyWithoutAutoOptIn()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"moxi-upgrade-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            // Schema v1 JSON with valid preference, unknown future field, and out-of-range hover delay
            var settingsPath = Path.Combine(dir, "settings.json");
            await File.WriteAllTextAsync(settingsPath, """
                {
                  "schemaVersion": 1,
                  "hoverToExpand": false,
                  "hoverDelayMs": 99999,
                  "unknownLegacyField": "keep-safe"
                }
                """);

            var store = new JsonSettingsStore(settingsPath);
            var migrated = await store.LoadAsync();
            Assert.Equal(MoxiSettings.CurrentSchemaVersion, migrated.SchemaVersion);
            Assert.False(migrated.HoverToExpand);
            Assert.Equal(MoxiSettings.MaxHoverDelayMs, migrated.HoverDelayMs);
            Assert.False(migrated.LaunchAtStartup);
            Assert.False(migrated.Behavior.StartHiddenInTray);
            Assert.Equal(SettingsLoadStatus.Loaded, store.LastLoadState.Status);

            // Clipboard monitoring never starts without explicit user consent
            var clipSvc = new FakeClipboardService();
            using var clipVm = new ClipboardViewModel(clipSvc, new ClipboardHistory());
            Assert.False(clipVm.IsEnabled);
            Assert.False(clipSvc.IsMonitoring);
            clipSvc.Emit("should-not-capture-before-consent");
            Assert.Empty(clipVm.Entries);

            clipVm.EnableCommand.Execute(null);
            Assert.True(clipVm.IsEnabled);
            Assert.True(clipSvc.IsMonitoring);
            clipVm.DisableAndEraseCommand.Execute(null);
            Assert.False(clipVm.IsEnabled);
            Assert.False(clipSvc.IsMonitoring);
            Assert.Empty(clipVm.Entries);

            // Fresh profile directory creation for Notes & Timer
            var notesPath = Path.Combine(dir, "nested", "notes.dat");
            var timerPath = Path.Combine(dir, "nested", "timer.json");
            using var noteStore = new WindowsNoteStore(notesPath);
            using var timerStore = new WindowsFocusTimerStore(timerPath);

            var emptyNotes = await noteStore.LoadAsync();
            Assert.False(emptyNotes.WasCorrupted);
            Assert.Empty(emptyNotes.Notes);

            var emptyTimer = await timerStore.LoadAsync();
            Assert.False(emptyTimer.WasCorrupted);
            Assert.Null(emptyTimer.Snapshot);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void TimerViewModel_ConstructedWithoutSyncContext_MarshalsCompletionToWpfDispatcher()
    {
        TimerViewModel? timerVm = null;
        var prevCtx = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var engine = new FocusTimerEngine();
            timerVm = new TimerViewModel(engine, new InMemoryTimerStore());
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(prevCtx);
        }

        using (timerVm)
        {
            AccessibilityTests.RunSta(() =>
            {
                var ctrl = new Moxi.App.Controls.TimerControl { DataContext = timerVm };
                var win = new System.Windows.Window
                {
                    Width = 300,
                    Height = 200,
                    ShowInTaskbar = false,
                    WindowStyle = System.Windows.WindowStyle.None,
                    Content = ctrl,
                };
                win.Show();
                timerVm!.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TimerViewModel.ProgressFraction))
                    {
                        Assert.True(win.Dispatcher.CheckAccess());
                    }
                };
                timerVm.StartOrPauseCommand.Execute(null);
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                win.Close();
            });
        }
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _s = new();
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public Task SaveAsync(MoxiSettings s, CancellationToken ct = default) { _s = s; return Task.CompletedTask; }
    }

    private sealed class InMemoryNoteStore : INoteStore
    {
        public IReadOnlyList<Note> SavedNotes { get; private set; } = [];
        public Task<NoteLoadResult> LoadAsync(CancellationToken ct = default) => Task.FromResult(new NoteLoadResult(SavedNotes));
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken ct = default) { SavedNotes = [.. notes]; return Task.CompletedTask; }
    }

    private sealed class InMemoryTimerStore : IFocusTimerStore
    {
        private FocusTimerSnapshot? _snap;
        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken ct = default) => Task.FromResult(new FocusTimerLoadResult(_snap));
        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken ct = default) { _snap = snapshot; return Task.CompletedTask; }
    }

    private sealed class FakeMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged { add { } remove { } }
        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions => [];
        public void Publish(MediaSessionSnapshot snap) { CurrentSnapshot = snap; SnapshotChanged?.Invoke(this, snap); }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task TogglePlayPauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SkipNextAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SkipPreviousAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.CompletedTask;
        public Task SelectSessionAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public bool StartMonitoring() { IsMonitoring = true; return true; }
        public void StopMonitoring() { IsMonitoring = false; }
        public void SetPaused(bool paused) => IsPaused = paused;
        public bool TrySetText(string text) => true;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public void Emit(string text)
        {
            if (IsMonitoring && !IsPaused)
            {
                TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, false, true));
                if (System.Windows.Application.Current?.Dispatcher is { HasShutdownStarted: false } d && !d.CheckAccess())
                {
                    d.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                }
            }
        }
        public void Dispose() { }
    }

    private sealed class FakeShellFileService : IShellFileService
    {
        public ShellPathMetadata? InspectPath(string path) => null;
        public bool RevealInExplorer(string fullPath) => false;
    }

    private sealed class FakeMetricsProvider : ISystemMetricsProvider
    {
        public SystemMetricsSnapshot Sample() => SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow);
        public void ResetBaselines() { }
        public void Dispose() { }
    }

    private sealed class FakeWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0)];
        public bool ShouldReduceMotion() => true;
    }
}
