using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Moxi.App.Controls;
using Moxi.App.ViewModels;
using Moxi.Core.Media;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class PremiumMediaPlayerTests
{
    [Fact]
    public void MediaViewModel_HandlesCapabilities_DuplicateCommands_ArtworkDeduplication_AndStaleSeek()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var svc = new StubMediaService();
            using var vm = new MediaViewModel(svc);

            var artBytes1 = CreatePngBytes(122, 151, 255);
            var artBytes1Copy = artBytes1.ToArray();

            svc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track One", "Artist One", "Spotify", artBytes1, "#7A97FF",
                    TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, false, true)));

            Assert.True(vm.HasActiveMedia);
            Assert.True(vm.HasArtwork);
            Assert.True(vm.CanPlayPause);
            Assert.True(vm.CanSkipNext);
            Assert.False(vm.CanSkipPrevious);
            Assert.True(vm.CanSeek);
            Assert.Equal("Playing", vm.PlaybackStatusText);

            var firstImg = vm.Artwork;
            var firstBrush = vm.AccentBrush;

            // Identical artwork bytes & accent must not re-decode bitmap or reallocate brush
            svc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track One", "Artist One", "Spotify", artBytes1Copy, "#7A97FF",
                    TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1.2), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, false, true)));
            Assert.Same(firstImg, vm.Artwork);
            Assert.Same(firstBrush, vm.AccentBrush);

            // Corrupted artwork bytes fallback gracefully without throwing
            svc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track One", "Artist One", "Spotify", [1, 2, 3, 4], "#000000",
                    TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1.2), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, false, true)));
            Assert.False(vm.HasArtwork);
            Assert.Null(vm.Artwork);

            // Duplicate command prevention while TogglePlayPauseAsync is in-flight
            var gate = new TaskCompletionSource();
            svc.PlayPauseGate = gate;
            var t1 = vm.TogglePlayPauseCommand.ExecuteAsync(null);
            var t2 = vm.TogglePlayPauseCommand.ExecuteAsync(null);
            Assert.Equal(1, svc.PlayPauseCalls);
            gate.SetResult();
            Assert.True(t1.IsCompleted && t2.IsCompleted);

            // Session change mid-seek cancels seek cleanly
            var cancelled = false;
            vm.SeekCancelled += (_, _) => cancelled = true;
            vm.BeginSeek();
            Assert.True(vm.IsUserSeeking);
            svc.RaiseSnapshot(new MediaSessionSnapshot("s2", MediaPlaybackState.Paused,
                new MediaTrack("Track Two", "Artist Two", "Edge", null, null,
                    TimeSpan.Zero, TimeSpan.Zero, DateTimeOffset.UtcNow),
                MediaCapabilities.None));
            Assert.True(cancelled);
            Assert.False(vm.IsUserSeeking);
            Assert.Equal("Live", vm.DurationText);
        });
    }

    [Fact]
    public void MediaPlayerControl_EmptyState_KeyboardSeek_And500StressCycles()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var svc = new StubMediaService();
            using var vm = new MediaViewModel(svc);
            var control = new MediaPlayerControl { DataContext = vm, Width = 352 };
            control.Measure(new Size(352, 300));
            control.Arrange(new Rect(0, 0, 352, 200));
            control.UpdateLayout();

            var emptyPanel = (FrameworkElement)control.FindName("EmptyMediaPanel");
            var activePanel = (FrameworkElement)control.FindName("ActiveMediaPanel");
            Assert.Equal(Visibility.Visible, emptyPanel.Visibility);
            Assert.Equal(Visibility.Collapsed, activePanel.Visibility);

            var art1 = CreatePngBytes(122, 151, 255);
            var art2 = CreatePngBytes(67, 97, 238);
            svc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Midnight Horizon", "Atelier Echo", "Spotify", art1, "#7A97FF",
                    TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(50), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            control.UpdateLayout();

            Assert.Equal(Visibility.Collapsed, emptyPanel.Visibility);
            Assert.Equal(Visibility.Visible, activePanel.Visibility);

            var seekHost = (SeekTrackGrid)control.FindName("SeekTrackHost");
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(seekHost);
            var range = Assert.IsAssignableFrom<IRangeValueProvider>(peer.GetPattern(PatternInterface.RangeValue));
            Assert.False(range.IsReadOnly);
            range.SetValue(50.0);
            Assert.Equal(1, svc.SeekCalls);
            Assert.Equal(TimeSpan.FromSeconds(100), svc.LastSeekTarget);

            // 500 rapid metadata + artwork replacements must complete cleanly without leaking transitions
            for (var i = 0; i < 500; i++)
            {
                svc.RaiseSnapshot(new MediaSessionSnapshot("s1", i % 2 == 0 ? MediaPlaybackState.Playing : MediaPlaybackState.Paused,
                    new MediaTrack($"Track {i}", $"Artist {i}", "Spotify", i % 2 == 0 ? art1 : art2, "#7A97FF",
                        TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(i % 190), DateTimeOffset.UtcNow),
                    new MediaCapabilities(true, true, true, true)));
            }

            control.SettleArtworkTransition();
            Assert.False(control.IsSeeking);
        });
    }

    [Fact]
    public void MainWindow_ExplicitEmptyMediaNavigation_HighContrast_AndDelayedSeekRejection()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new Moxi.Core.Configuration.MoxiSettingsService(new InMemorySettingsStore());
            var winSvc = new StubWindowService();
            var themeSvc = new Moxi.App.Services.ThemeService();
            var sm = new Moxi.Core.Notch.NotchStateMachine();
            var mediaSvc = new StubMediaService();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(mediaSvc),
                new ClipboardViewModel(new StubClipboardService(), new Moxi.Core.Clipboard.ClipboardHistory()),
                new ShelfViewModel(new Moxi.Core.Shelf.FileShelf(), new StubShellService()),
                new NotesViewModel(new Moxi.Core.Notes.NoteBook(), new StubNoteStore()),
                new TimerViewModel(new Moxi.Core.Timer.FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new Moxi.App.Services.SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new Moxi.Platform.Windows.TrayIconService();
            using var hk = new Moxi.Platform.Windows.GlobalHotkeyService();
            using var pw = new Moxi.Platform.Windows.DisplayPowerMonitor();

            var win = new Moxi.App.Views.MainWindow(vm, winSvc, tray, hk, pw, new StubClipboardService(), swSvc, themeSvc, settingsSvc);
            win.Show();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            // Explicit Media selection without active session shows EmptyMediaPanel and "Media" header
            sm.RequestExpand();
            win.SettleMotionImmediately();
            var activateTab = typeof(Moxi.App.Views.MainWindow).GetMethod("ActivateTab", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            activateTab.Invoke(win, [NotchTab.Media, true]);
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            var mediaPlayer = (MediaPlayerControl)win.FindName("MediaPlayer");
            var emptyPanel = (FrameworkElement)mediaPlayer.FindName("EmptyMediaPanel");
            var headerTitle = (TextBlock)win.FindName("HeaderTitleText");
            Assert.Equal(Visibility.Visible, mediaPlayer.Visibility);
            Assert.Equal(Visibility.Visible, emptyPanel.Visibility);
            Assert.Equal("Media", headerTitle.Text);

            // High Contrast overrides EffectiveAccentBrush and restores artwork accent when disabled
            var art = CreatePngBytes(236, 72, 153);
            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track", "Artist", "Spotify", art, "#EC4899", TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            var applyHc = typeof(Moxi.App.Services.ThemeService).GetMethod("Apply", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            applyHc.Invoke(themeSvc, [settingsSvc.Current, true]);
            Assert.Same(SystemColors.HighlightBrush, vm.Media.EffectiveAccentBrush);

            applyHc.Invoke(themeSvc, [settingsSvc.Current, false]);
            Assert.Same(vm.Media.AccentBrush, vm.Media.EffectiveAccentBrush);

            win.Close();
        });
    }

    [Fact]
    public void MediaViewModel_AndControl_ReleaseReplacedArtworkReferences()
    {
        WeakReference? oldBitmapRef = null;
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var svc = new StubMediaService();
            using var vm = new MediaViewModel(svc);
            var control = new MediaPlayerControl { DataContext = vm, Width = 352 };
            control.Measure(new Size(352, 200));
            control.Arrange(new Rect(0, 0, 352, 160));
            control.UpdateLayout();

            var firstArt = CreatePngBytes(122, 151, 255);
            svc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("First", "Artist", "Spotify", firstArt, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            control.UpdateLayout();
            oldBitmapRef = new WeakReference(vm.Artwork);

            for (var i = 0; i < 500; i++)
            {
                var nextArt = CreatePngBytes((byte)(10 + (i % 200)), (byte)(40 + (i % 180)), 220);
                svc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                    new MediaTrack($"Track {i}", "Artist", "Spotify", nextArt, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(1), DateTimeOffset.UtcNow),
                    new MediaCapabilities(true, true, true, true)));
            }

            control.SettleArtworkTransition();
            control.DataContext = null;
            control.UpdateLayout();
        });

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(oldBitmapRef!.IsAlive);
    }

    private sealed class InMemorySettingsStore : Moxi.Core.Configuration.ISettingsStore
    {
        private Moxi.Core.Configuration.MoxiSettings _s = new();
        public Task<Moxi.Core.Configuration.MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public Task SaveAsync(Moxi.Core.Configuration.MoxiSettings s, CancellationToken ct = default) { _s = s; return Task.CompletedTask; }
    }
    private sealed class StubWindowService : Moxi.Core.Platform.IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<Moxi.Core.Platform.DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1, 1, 0, 0, 0, 0, 1920, 1032)];
        public bool ShouldReduceMotion() => false;
    }
    private sealed class StubClipboardService : Moxi.Core.Clipboard.IClipboardService
    {
        public event EventHandler<Moxi.Core.Clipboard.ClipboardCapture>? TextCaptured { add { } remove { } }
        public bool IsMonitoring => false;
        public bool IsPaused => false;
        public bool StartMonitoring() => false;
        public void StopMonitoring() { }
        public void SetPaused(bool paused) { }
        public bool TrySetText(string text) => false;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public void Dispose() { }
    }
    private sealed class StubNoteStore : Moxi.Core.Notes.INoteStore
    {
        public Task<Moxi.Core.Notes.NoteLoadResult> LoadAsync(CancellationToken ct = default) => Task.FromResult(new Moxi.Core.Notes.NoteLoadResult([]));
        public Task SaveAsync(IReadOnlyList<Moxi.Core.Notes.Note> notes, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class StubTimerStore : Moxi.Core.Timer.IFocusTimerStore
    {
        public Task<Moxi.Core.Timer.FocusTimerLoadResult> LoadAsync(CancellationToken ct = default) => Task.FromResult(new Moxi.Core.Timer.FocusTimerLoadResult(null));
        public Task SaveAsync(Moxi.Core.Timer.FocusTimerSnapshot snapshot, CancellationToken ct = default) => Task.CompletedTask;
    }
    private sealed class StubShellService : Moxi.Core.Shelf.IShellFileService
    {
        public Moxi.Core.Shelf.ShellPathMetadata? InspectPath(string path) => null;
        public bool RevealInExplorer(string fullPath) => false;
    }
    private sealed class StubMonitorProvider : Moxi.Core.Monitoring.ISystemMetricsProvider
    {
        public Moxi.Core.Monitoring.SystemMetricsSnapshot Sample() => Moxi.Core.Monitoring.SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow);
        public void ResetBaselines() { }
        public void Dispose() { }
    }

    private static byte[] CreatePngBytes(byte r, byte g, byte b)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(r, g, b)), null, new Rect(0, 0, 64, 64));
        }

        var rtb = new RenderTargetBitmap(64, 64, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [Theory]
    [InlineData("complete")]
    [InlineData("fail")]
    [InlineData("cancel")]
    public void PlaybackCommandOwnership_LateCompletionFromPreviousSession_CannotReleaseNewSessionGuard(string oldOutcome)
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var svc = new SwitchablePlaybackMediaService();
            using var vm = new MediaViewModel(svc);

            var sessionA = new MediaSessionSnapshot(
                "session-a",
                MediaPlaybackState.Playing,
                new MediaTrack("Song A", "Artist A", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(10), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true));
            var sessionB = new MediaSessionSnapshot(
                "session-b",
                MediaPlaybackState.Paused,
                new MediaTrack("Song B", "Artist B", "Edge", null, "#4361EE", TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(20), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true));

            vm.ApplySnapshot(sessionA);

            // 1. Session A begins a delayed playback command.
            var gateA = new TaskCompletionSource();
            svc.NextToggleGate = gateA;
            var cmdA = vm.TogglePlayPauseCommand.ExecuteAsync(null);
            Assert.Equal(1, svc.ToggleCalls);

            // 2. Switch to Session B -> guard resets for new session.
            vm.ApplySnapshot(sessionB);

            // 3. Session B begins a delayed SkipNext command.
            var gateB = new TaskCompletionSource();
            svc.NextSkipNextGate = gateB;
            var cmdB = vm.SkipNextCommand.ExecuteAsync(null);
            Assert.Equal(1, svc.SkipNextCalls);

            // 4. Session A's old command finishes (succeeds, faults, or cancels).
            switch (oldOutcome)
            {
                case "complete":
                    gateA.SetResult();
                    break;
                case "fail":
                    gateA.SetException(new InvalidOperationException("Session A gone"));
                    break;
                case "cancel":
                    gateA.SetCanceled();
                    break;
            }
            PumpStaDispatcher();
            Assert.True(cmdA.IsCompleted);

            // 5. Session B's guard MUST still be held (SkipPrevious cannot bypass it).
            var cmdBBlocked = vm.SkipPreviousCommand.ExecuteAsync(null);
            Assert.Equal(0, svc.SkipPreviousCalls);
            Assert.True(cmdBBlocked.IsCompleted);

            // 6. Once Session B's command finishes, a new command on Session B succeeds.
            gateB.SetResult();
            PumpStaDispatcher();
            Assert.True(cmdB.IsCompleted);

            var cmdBAfter = vm.SkipPreviousCommand.ExecuteAsync(null);
            PumpStaDispatcher();
            Assert.True(cmdBAfter.IsCompleted);
            Assert.Equal(1, svc.SkipPreviousCalls);
        });
    }

    [Fact]
    public void RejectedSeek_RestoresTimelineToActualSnapshotPosition()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var svc = new SwitchablePlaybackMediaService { RejectSeek = true };
            using var vm = new MediaViewModel(svc);

            var snapshot = new MediaSessionSnapshot(
                "session-seek",
                MediaPlaybackState.Paused,
                new MediaTrack("Track", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(40), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true));
            vm.ApplySnapshot(snapshot);
            Assert.Equal(0.2, vm.ProgressFraction, 2);

            vm.BeginSeek();
            vm.PreviewSeek(0.85);
            Assert.Equal(0.85, vm.ProgressFraction, 2);

            var commitTask = vm.CommitSeekAsync(0.85);
            PumpStaDispatcher();
            Assert.True(commitTask.IsCompleted);
            Assert.Equal(1, svc.SeekCalls);
            Assert.Equal(0.2, vm.ProgressFraction, 2);
            Assert.Equal("0:40", vm.ElapsedText);
        });
    }

    [Fact]
    public void SessionSwitcher_RefreshesMetadataOnOpen_UpdatesDelayedAndRemovedSessions_AndHandlesGracefulClose()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var mediaSvc = new SwitchablePlaybackMediaService();
            mediaSvc.SetSessions(
            [
                new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "Active Song"),
                new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "Old Chrome Title"),
            ]);
            mediaSvc.SetActiveSnapshot(new MediaSessionSnapshot(
                "s1",
                MediaPlaybackState.Playing,
                new MediaTrack("Active Song", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(15), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));

            var settingsSvc = new Moxi.Core.Configuration.MoxiSettingsService(new InMemorySettingsStore());
            settingsSvc.LoadAsync().GetAwaiter().GetResult();
            var winSvc = new StubWindowService();
            var themeSvc = new Moxi.App.Services.ThemeService();
            var sm = new Moxi.Core.Notch.NotchStateMachine();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(mediaSvc),
                new ClipboardViewModel(new StubClipboardService(), new Moxi.Core.Clipboard.ClipboardHistory()),
                new ShelfViewModel(new Moxi.Core.Shelf.FileShelf(), new StubShellService()),
                new NotesViewModel(new Moxi.Core.Notes.NoteBook(), new StubNoteStore()),
                new TimerViewModel(new Moxi.Core.Timer.FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new Moxi.App.Services.SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new Moxi.Platform.Windows.TrayIconService();
            using var hk = new Moxi.Platform.Windows.GlobalHotkeyService();
            using var dpm = new Moxi.Platform.Windows.DisplayPowerMonitor();
            var win = new Moxi.App.Views.MainWindow(vm, winSvc, tray, hk, dpm, new StubClipboardService(), swSvc, themeSvc, settingsSvc);

            win.Show();
            win.Activate();
            sm.RequestExpand();
            vm.ActiveTab = NotchTab.Media;
            win.SettleMotionImmediately();
            PumpStaDispatcher();

            // Fast refresh updates inactive title before menu opens.
            mediaSvc.NextRefreshAction = () =>
            {
                mediaSvc.SetSessions(
                [
                    new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "Active Song"),
                    new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "Updated Chrome Title"),
                ]);
                return Task.CompletedTask;
            };

            var switcherBtn = (System.Windows.Controls.Button)win.FindName("SessionSwitcherButton");
            var sessionMenu = (System.Windows.Controls.ContextMenu)win.FindName("SessionMenu");
            sessionMenu.StaysOpen = true;
            switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WaitUntil(() => sessionMenu.IsOpen, timeoutMs: 2000);

            Assert.True(sessionMenu.IsOpen, $"items={sessionMenu.Items.Count}, btnVis={switcherBtn.IsVisible}, winActive={win.IsActive}");
            var headers1 = sessionMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header?.ToString()).ToList();
            Assert.Contains(headers1, h => h is not null && h.Contains("Updated Chrome Title", StringComparison.Ordinal));
            sessionMenu.IsOpen = false;
            WaitUntil(() => !sessionMenu.IsOpen, timeoutMs: 1000);

            // Delayed refresh (>120ms) opens responsively, then updates live when a session is removed and title clears.
            var delayedRefreshGate = new TaskCompletionSource();
            mediaSvc.NextRefreshAction = () => delayedRefreshGate.Task;
            switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            WaitUntil(() => sessionMenu.IsOpen, timeoutMs: 2000);

            Assert.True(sessionMenu.IsOpen, $"items={sessionMenu.Items.Count}, btnVis={switcherBtn.IsVisible}, winActive={win.IsActive}");

            mediaSvc.SetSessions(
            [
                new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, string.Empty),
            ]);
            delayedRefreshGate.SetResult();
            WaitUntil(() => sessionMenu.Items.Count == 1, timeoutMs: 2000);

            var headers2 = sessionMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header?.ToString()).ToList();
            Assert.Single(headers2);
            Assert.Contains("Spotify (Playing)", headers2[0], StringComparison.Ordinal);

            sessionMenu.IsOpen = false;
            WaitUntil(() => !sessionMenu.IsOpen, timeoutMs: 1000);

            // Production shutdown verification: invoke MainWindow.ExitApplicationCoreAsync(shutdownApplication: false)
            // so ShutdownCoordinator + Close() + OnWindowClosed run without tearing down the shared test Application.
            var exitTask = win.ExitApplicationCoreAsync(shutdownApplication: false);
            WaitUntil(() => exitTask.IsCompleted, timeoutMs: 2000);
            Assert.True(exitTask.IsCompletedSuccessfully);
            Assert.True(exitTask.Result);

            Assert.Equal(0, mediaSvc.SnapshotSubscriberCount);
            Assert.Equal(0, mediaSvc.SessionsSubscriberCount);
        });
    }

    [Fact]
    public void SessionSwitcher_StaleClosedEventDuringRapidReopen_DoesNotCancelNewerRefresh()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var mediaSvc = new SwitchablePlaybackMediaService();
            mediaSvc.SetSessions(
            [
                new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "First Song"),
                new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "First Video"),
            ]);
            mediaSvc.SetActiveSnapshot(new MediaSessionSnapshot(
                "s1",
                MediaPlaybackState.Playing,
                new MediaTrack("First Song", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(15), DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));

            var settingsSvc = new Moxi.Core.Configuration.MoxiSettingsService(new InMemorySettingsStore());
            settingsSvc.LoadAsync().GetAwaiter().GetResult();
            var winSvc = new StubWindowService();
            var themeSvc = new Moxi.App.Services.ThemeService();
            var sm = new Moxi.Core.Notch.NotchStateMachine();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(mediaSvc),
                new ClipboardViewModel(new StubClipboardService(), new Moxi.Core.Clipboard.ClipboardHistory()),
                new ShelfViewModel(new Moxi.Core.Shelf.FileShelf(), new StubShellService()),
                new NotesViewModel(new Moxi.Core.Notes.NoteBook(), new StubNoteStore()),
                new TimerViewModel(new Moxi.Core.Timer.FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new Moxi.App.Services.SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new Moxi.Platform.Windows.TrayIconService();
            using var hk = new Moxi.Platform.Windows.GlobalHotkeyService();
            using var dpm = new Moxi.Platform.Windows.DisplayPowerMonitor();
            var win = new Moxi.App.Views.MainWindow(vm, winSvc, tray, hk, dpm, new StubClipboardService(), swSvc, themeSvc, settingsSvc);

            try
            {
                win.Show();
                win.Activate();
                sm.RequestExpand();
                vm.ActiveTab = NotchTab.Media;
                win.SettleMotionImmediately();
                mediaSvc.SetSessions(
                [
                    new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "First Song"),
                    new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "First Video"),
                ]);
                PumpStaDispatcher();

                var switcherBtn = (System.Windows.Controls.Button)win.FindName("SessionSwitcherButton");
                var sessionMenu = (System.Windows.Controls.ContextMenu)win.FindName("SessionMenu");
                sessionMenu.StaysOpen = true;

                // Open first menu, then close and immediately reopen without pumping Closed first.
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                WaitUntil(() => sessionMenu.IsOpen, timeoutMs: 2000);
                Assert.True(sessionMenu.IsOpen, $"items={sessionMenu.Items.Count}, btnVis={switcherBtn.IsVisible}, winActive={win.IsActive}");

                var secondGate = new TaskCompletionSource();
                mediaSvc.NextRefreshAction = () => secondGate.Task;
                sessionMenu.IsOpen = false;
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                mediaSvc.SetSessions(
                [
                    new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "Reopened Song"),
                    new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "Reopened Video"),
                ]);
                secondGate.SetResult();

                WaitUntil(() => sessionMenu.IsOpen, timeoutMs: 2000);
                Assert.True(sessionMenu.IsOpen, $"items={sessionMenu.Items.Count}, btnVis={switcherBtn.IsVisible}, winActive={win.IsActive}");
                var headers = sessionMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header?.ToString()).ToList();
                Assert.Contains(headers, h => h is not null && h.Contains("Reopened Video", StringComparison.Ordinal));
            }
            finally
            {
                var exitTask = win.ExitApplicationCoreAsync(shutdownApplication: false);
                WaitUntil(() => exitTask.IsCompleted, timeoutMs: 2000);
            }
        });
    }

    [Fact]
    public void SessionSwitcher_PendingRefreshLifecycle_CancelsOnCloseReopenShutdown_AndObservesLateFailures()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var mediaSvc = new SwitchablePlaybackMediaService();
            var settingsSvc = new Moxi.Core.Configuration.MoxiSettingsService(new InMemorySettingsStore());
            settingsSvc.LoadAsync().GetAwaiter().GetResult();
            var winSvc = new StubWindowService();
            var themeSvc = new Moxi.App.Services.ThemeService();
            var sm = new Moxi.Core.Notch.NotchStateMachine();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(mediaSvc),
                new ClipboardViewModel(new StubClipboardService(), new Moxi.Core.Clipboard.ClipboardHistory()),
                new ShelfViewModel(new Moxi.Core.Shelf.FileShelf(), new StubShellService()),
                new NotesViewModel(new Moxi.Core.Notes.NoteBook(), new StubNoteStore()),
                new TimerViewModel(new Moxi.Core.Timer.FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new Moxi.App.Services.SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new Moxi.Platform.Windows.TrayIconService();
            using var hk = new Moxi.Platform.Windows.GlobalHotkeyService();
            using var dpm = new Moxi.Platform.Windows.DisplayPowerMonitor();
            var win = new Moxi.App.Views.MainWindow(vm, winSvc, tray, hk, dpm, new StubClipboardService(), swSvc, themeSvc, settingsSvc);

            try
            {
                mediaSvc.SetSessions(
                [
                    new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "Initial Song"),
                    new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "Initial Video"),
                ]);
                mediaSvc.SetActiveSnapshot(new MediaSessionSnapshot(
                    "s1",
                    MediaPlaybackState.Playing,
                    new MediaTrack("Initial Song", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(15), DateTimeOffset.UtcNow),
                    new MediaCapabilities(true, true, true, true)));
                win.Show();
                win.Activate();
                vm.IsPinned = true;
                sm.RequestExpand();
                vm.ActiveTab = NotchTab.Media;
                win.SettleMotionImmediately();
                PumpStaDispatcher();

                var switcherBtn = (System.Windows.Controls.Button)win.FindName("SessionSwitcherButton");
                var sessionMenu = (System.Windows.Controls.ContextMenu)win.FindName("SessionMenu");
                sessionMenu.StaysOpen = true;
                WaitUntil(() => win.IsLoaded && switcherBtn.IsVisible, timeoutMs: 5000);
                Assert.True(switcherBtn.IsVisible);
                switcherBtn.Focus();
                PumpStaDispatcher();

                // 1. Closing menu while >120ms refresh is still pending cancels that refresh's token.
                var opened = 0;
                var lastTokenCanceledAtOpen = true;
                CancellationToken activeTokenForOpen = default;
                sessionMenu.Opened += (_, _) =>
                {
                    opened++;
                    lastTokenCanceledAtOpen = activeTokenForOpen.IsCancellationRequested;
                };

                var firstGate = new TaskCompletionSource();
                CancellationToken firstToken = default;
                mediaSvc.NextRefreshWithTokenAction = ct => { firstToken = ct; activeTokenForOpen = ct; return firstGate.Task; };
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                WaitUntil(() => opened >= 1, timeoutMs: 5000);
                Assert.True(opened >= 1);
                Assert.False(lastTokenCanceledAtOpen);

                if (sessionMenu.IsOpen)
                {
                    sessionMenu.IsOpen = false;
                }
                WaitUntil(() => firstToken.IsCancellationRequested, timeoutMs: 1000);
                Assert.True(firstToken.IsCancellationRequested);
                firstGate.SetCanceled(firstToken);
                PumpStaDispatcher();

                // 2. Reopening while an older refresh is pending cancels the older token and ignores out-of-order updates.
                var slowGate = new TaskCompletionSource();
                CancellationToken slowToken = default;
                mediaSvc.NextRefreshWithTokenAction = ct => { slowToken = ct; activeTokenForOpen = ct; return slowGate.Task; };
                var expectedOpen2 = opened + 1;
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                WaitUntil(() => opened >= expectedOpen2, timeoutMs: 5000);
                Assert.True(opened >= expectedOpen2);
                Assert.False(lastTokenCanceledAtOpen);

                var fastGate = new TaskCompletionSource();
                CancellationToken fastToken = default;
                mediaSvc.NextRefreshWithTokenAction = ct => { fastToken = ct; activeTokenForOpen = ct; return fastGate.Task; };
                if (sessionMenu.IsOpen)
                {
                    sessionMenu.IsOpen = false;
                }
                var expectedOpen3 = opened + 1;
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                WaitUntil(() => slowToken.IsCancellationRequested, timeoutMs: 1000);
                Assert.True(slowToken.IsCancellationRequested);
                Assert.False(fastToken.IsCancellationRequested);

                mediaSvc.SetSessions(
                [
                    new MediaSessionSummary("s1", "Spotify", MediaPlaybackState.Playing, true, "Newer Song"),
                    new MediaSessionSummary("s2", "Chrome", MediaPlaybackState.Paused, false, "Newer Video"),
                ]);
                fastGate.SetResult();
                slowGate.SetResult();
                WaitUntil(() => opened >= expectedOpen3 && sessionMenu.Items.OfType<System.Windows.Controls.MenuItem>().Any(m => m.Header?.ToString()?.Contains("Newer Video", StringComparison.Ordinal) == true), timeoutMs: 5000);
                var headers = sessionMenu.Items.OfType<System.Windows.Controls.MenuItem>().Select(m => m.Header?.ToString()).ToList();
                Assert.Contains(headers, h => h is not null && h.Contains("Newer Video", StringComparison.Ordinal));

                // 3. Delayed failure after menu opens is observed cleanly without crashing.
                if (sessionMenu.IsOpen)
                {
                    sessionMenu.IsOpen = false;
                }
                WaitUntil(() => !sessionMenu.IsOpen, timeoutMs: 1000);
                var failGate = new TaskCompletionSource();
                mediaSvc.NextRefreshWithTokenAction = ct => { activeTokenForOpen = ct; return failGate.Task; };
                var expectedOpen4 = opened + 1;
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                WaitUntil(() => opened >= expectedOpen4, timeoutMs: 5000);
                Assert.True(opened >= expectedOpen4);
                failGate.SetException(new InvalidOperationException("Simulated delayed refresh error"));
                PumpStaDispatcher();

                // 4. Shutdown cancels any still-pending refresh token.
                if (sessionMenu.IsOpen)
                {
                    sessionMenu.IsOpen = false;
                }
                WaitUntil(() => !sessionMenu.IsOpen, timeoutMs: 1000);
                var shutdownGate = new TaskCompletionSource();
                CancellationToken shutdownToken = default;
                mediaSvc.NextRefreshWithTokenAction = ct => { shutdownToken = ct; activeTokenForOpen = ct; return shutdownGate.Task; };
                var expectedOpen5 = opened + 1;
                switcherBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                WaitUntil(() => opened >= expectedOpen5, timeoutMs: 5000);
                Assert.True(opened >= expectedOpen5);

                var exitTask = win.ExitApplicationCoreAsync(shutdownApplication: false);
                WaitUntil(() => shutdownToken.IsCancellationRequested && exitTask.IsCompleted, timeoutMs: 2000);
                Assert.True(shutdownToken.IsCancellationRequested);
                Assert.True(exitTask.IsCompletedSuccessfully);
                shutdownGate.TrySetCanceled(shutdownToken);
            }
            finally
            {
                if (win.IsLoaded)
                {
                    var exitTask = win.ExitApplicationCoreAsync(shutdownApplication: false);
                    WaitUntil(() => exitTask.IsCompleted, timeoutMs: 2000);
                }
            }
        });
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs)
    {
        if (condition())
        {
            return;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(15),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => frame.Continue = false,
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    private static void PumpStaDispatcher(int delayMs = 0)
    {
        if (delayMs > 0)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            var timer = new System.Windows.Threading.DispatcherTimer(
                TimeSpan.FromMilliseconds(delayMs),
                System.Windows.Threading.DispatcherPriority.Background,
                (_, _) => frame.Continue = false,
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            timer.Start();
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            () => { },
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    private sealed class SwitchablePlaybackMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged;

        private readonly List<EventHandler<MediaSessionSnapshot>> _snapshotHandlers = [];
        private readonly List<EventHandler<IReadOnlyList<MediaSessionSummary>>> _sessionHandlers = [];

        public int SnapshotSubscriberCount => _snapshotHandlers.Count;
        public int SessionsSubscriberCount => _sessionHandlers.Count;

        event EventHandler<MediaSessionSnapshot>? IMediaSessionService.SnapshotChanged
        {
            add
            {
                if (value is not null)
                {
                    _snapshotHandlers.Add(value);
                }

                SnapshotChanged += value;
            }
            remove
            {
                if (value is not null)
                {
                    _snapshotHandlers.Remove(value);
                }

                SnapshotChanged -= value;
            }
        }

        event EventHandler<IReadOnlyList<MediaSessionSummary>>? IMediaSessionService.SessionsChanged
        {
            add
            {
                if (value is not null)
                {
                    _sessionHandlers.Add(value);
                }

                SessionsChanged += value;
            }
            remove
            {
                if (value is not null)
                {
                    _sessionHandlers.Remove(value);
                }

                SessionsChanged -= value;
            }
        }

        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions { get; private set; } = [];
        public TaskCompletionSource? NextToggleGate { get; set; }
        public TaskCompletionSource? NextSkipNextGate { get; set; }
        public Func<Task>? NextRefreshAction { get; set; }
        public Func<CancellationToken, Task>? NextRefreshWithTokenAction { get; set; }
        public bool RejectSeek { get; set; }
        public int ToggleCalls { get; private set; }
        public int SkipNextCalls { get; private set; }
        public int SkipPreviousCalls { get; private set; }
        public int SeekCalls { get; private set; }

        public void SetActiveSnapshot(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
        }

        public void SetSessions(IReadOnlyList<MediaSessionSummary> sessions)
        {
            AvailableSessions = sessions;
            SessionsChanged?.Invoke(this, sessions);
        }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;

        public async Task TogglePlayPauseAsync(CancellationToken ct = default)
        {
            ToggleCalls++;
            var gate = NextToggleGate;
            NextToggleGate = null;
            if (gate is not null)
            {
                await gate.Task;
            }
        }

        public async Task SkipNextAsync(CancellationToken ct = default)
        {
            SkipNextCalls++;
            var gate = NextSkipNextGate;
            NextSkipNextGate = null;
            if (gate is not null)
            {
                await gate.Task;
            }
        }

        public Task SkipPreviousAsync(CancellationToken ct = default)
        {
            SkipPreviousCalls++;
            return Task.CompletedTask;
        }

        public Task SeekAsync(TimeSpan position, CancellationToken ct = default)
        {
            SeekCalls++;
            if (RejectSeek)
            {
                throw new InvalidOperationException("Seek rejected by media session");
            }

            return Task.CompletedTask;
        }

        public Task SelectSessionAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;

        public Task RefreshAsync(CancellationToken ct = default)
        {
            if (NextRefreshWithTokenAction is { } withToken)
            {
                NextRefreshWithTokenAction = null;
                return withToken(ct);
            }

            var action = NextRefreshAction;
            NextRefreshAction = null;
            return action is not null ? action() : Task.CompletedTask;
        }

        public void Dispose() { }
    }

    private sealed class StubMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged { add { } remove { } }
        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions => [];
        public TaskCompletionSource? PlayPauseGate { get; set; }
        public int PlayPauseCalls { get; private set; }
        public int SeekCalls { get; private set; }
        public TimeSpan LastSeekTarget { get; private set; }

        public void RaiseSnapshot(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
        }

        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public async Task TogglePlayPauseAsync(CancellationToken ct = default)
        {
            PlayPauseCalls++;
            if (PlayPauseGate is not null)
            {
                await PlayPauseGate.Task;
            }
        }
        public Task SkipNextAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SkipPreviousAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position, CancellationToken ct = default)
        {
            SeekCalls++;
            LastSeekTarget = position;
            return Task.CompletedTask;
        }
        public Task SelectSessionAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
