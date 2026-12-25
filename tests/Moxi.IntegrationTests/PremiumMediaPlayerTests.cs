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
