using System.Windows;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.App.Views;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Monitoring;
using Moxi.Core.Motion;
using Moxi.Core.Notch;
using Moxi.Core.Notes;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Timer;
using Moxi.Platform.Windows;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class MotionIntegrationTests
{
    [Fact]
    public void AnimationsResourceDictionary_ContainsAlignedMotionTokens()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var dict = new ResourceDictionary
            {
                Source = new Uri("/Moxi;component/Themes/Animations.xaml", UriKind.Relative),
            };
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(240)), (Duration)dict["MoxiExpandDuration"]);
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(190)), (Duration)dict["MoxiCollapseDuration"]);
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(140)), (Duration)dict["MoxiContentFadeInDuration"]);
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(90)), (Duration)dict["MoxiContentFadeOutDuration"]);
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(150)), (Duration)dict["MoxiWidgetSwitchDuration"]);
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(65)), (Duration)dict["MoxiButtonPressDuration"]);
            Assert.Equal(new Duration(TimeSpan.FromMilliseconds(110)), (Duration)dict["MoxiButtonReleaseDuration"]);
        });
    }

    [Fact]
    public void MainWindow_MidAnimationHideAndReduceMotion_SettlesCleanlyWithZeroOutstanding()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
            var winSvc = new StubWindowService();
            var themeSvc = new ThemeService();
            var sm = new NotchStateMachine();
            var mediaSvc = new StubMediaService();
            var clipSvc = new StubClipboardService();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(mediaSvc),
                new ClipboardViewModel(clipSvc, new ClipboardHistory()),
                new ShelfViewModel(new FileShelf(), new StubShellService()),
                new NotesViewModel(new NoteBook(), new StubNoteStore()),
                new TimerViewModel(new FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));

            var swSvc = new SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new TrayIconService();
            using var hk = new GlobalHotkeyService();
            using var pw = new DisplayPowerMonitor();

            var win = new MainWindow(vm, winSvc, tray, hk, pw, clipSvc, swSvc, themeSvc, settingsSvc);
            win.Show();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            // Start normal expansion, then hide mid-animation -> must settle immediately
            sm.RequestExpand();
            win.Hide();
            var statsAfterHide = win.GetMotionStats();
            Assert.Equal(0, statsAfterHide.Outstanding);

            // Show again, switch widgets rapidly, then toggle ReduceMotion Off -> settles cleanly
            win.Show();
            sm.RequestExpand();
            vm.ActiveTab = NotchTab.Timer;
            vm.ActiveTab = NotchTab.Notes;
            vm.ActiveTab = NotchTab.Home;
            settingsSvc.UpdateAsync(s => s with { Appearance = s.Appearance with { MotionMode = "Off" } }).GetAwaiter().GetResult();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            var finalStats = win.GetMotionStats();
            Assert.Equal(0, finalStats.Outstanding);
            win.Close();
        });
    }

    [Fact]
    public void MotionBehavior_OffMode_SnapsToggleAndButtonScaleWithoutAnimation()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsDict = new ResourceDictionary
            {
                Source = new Uri("/Moxi;component/Themes/Settings.xaml", UriKind.Relative),
            };
            var toggleStyle = Assert.IsType<Style>(settingsDict["SettingsToggleStyle"]);

            var host = new Window
            {
                Width = 200,
                Height = 120,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
            };
            var toggle = new System.Windows.Controls.Primitives.ToggleButton { Style = toggleStyle };
            MotionBehavior.SetEffectiveMode(host, MotionMode.Off);
            host.Content = toggle;
            host.Show();
            host.UpdateLayout();

            toggle.IsChecked = true;
            host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var tt = Assert.IsType<System.Windows.Media.TranslateTransform>(toggle.Template.FindName("ThumbTransform", toggle));
            Assert.Equal(16.0, tt.X, 2);

            toggle.IsChecked = false;
            host.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(0.0, tt.X, 2);

            host.Close();
        });
    }

    [Fact]
    public void LiveReducedMotionChanged_UpdatesOpenMainWindowAndSettingsWindowAndSettlesActiveAnimations()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
            var winSvc = new StubWindowService();
            var themeSvc = new ThemeService();
            var sm = new NotchStateMachine();
            var mediaSvc = new StubMediaService();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(mediaSvc),
                new ClipboardViewModel(new StubClipboardService(), new ClipboardHistory()),
                new ShelfViewModel(new FileShelf(), new StubShellService()),
                new NotesViewModel(new NoteBook(), new StubNoteStore()),
                new TimerViewModel(new FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new TrayIconService();
            using var hk = new GlobalHotkeyService();
            using var pw = new DisplayPowerMonitor();

            var mainWin = new MainWindow(vm, winSvc, tray, hk, pw, new StubClipboardService(), swSvc, themeSvc, settingsSvc);
            mainWin.Show();
            var settingsWin = swSvc.Show(SettingsSectionId.General);
            mainWin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.Equal(MotionMode.Full, MotionBehavior.GetEffectiveMode(mainWin));
            Assert.Equal(MotionMode.Full, MotionBehavior.GetEffectiveMode(settingsWin));

            // Start active expansion + widget switch, then simulate Windows turning off animations
            sm.RequestExpand();
            vm.ActiveTab = NotchTab.Timer;
            winSvc.SimulateReducedMotion(true);
            mainWin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.Equal(MotionMode.Off, MotionBehavior.GetEffectiveMode(mainWin));
            Assert.Equal(MotionMode.Off, MotionBehavior.GetEffectiveMode(settingsWin));
            Assert.Equal(0, mainWin.GetMotionStats().Outstanding);
            Assert.Equal(NotchState.Expanded, sm.CurrentState);

            // Restoring Windows animations restores Full mode on both open windows
            winSvc.SimulateReducedMotion(false);
            mainWin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(MotionMode.Full, MotionBehavior.GetEffectiveMode(mainWin));
            Assert.Equal(MotionMode.Full, MotionBehavior.GetEffectiveMode(settingsWin));

            // Explicit Off mode stays Off even when OS restores animations
            settingsSvc.UpdateAsync(s => s with { Appearance = s.Appearance with { MotionMode = "Off" } }).GetAwaiter().GetResult();
            winSvc.SimulateReducedMotion(false);
            mainWin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(MotionMode.Off, MotionBehavior.GetEffectiveMode(mainWin));

            // Closing SettingsWindow unsubscribes cleanly without throwing on later OS events
            settingsWin.ForceCloseWithoutPrompt();
            winSvc.SimulateReducedMotion(true);
            mainWin.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            mainWin.Close();
        });
    }

    [Fact]
    public void MainWindow_CenteredClipAndSingleLayerHitTesting_DuringIntermediateFrame()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
            var winSvc = new StubWindowService();
            var themeSvc = new ThemeService();
            var sm = new NotchStateMachine();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(new StubMediaService()),
                new ClipboardViewModel(new StubClipboardService(), new ClipboardHistory()),
                new ShelfViewModel(new FileShelf(), new StubShellService()),
                new NotesViewModel(new NoteBook(), new StubNoteStore()),
                new TimerViewModel(new FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new TrayIconService();
            using var hk = new GlobalHotkeyService();
            using var pw = new DisplayPowerMonitor();

            var win = new MainWindow(vm, winSvc, tray, hk, pw, new StubClipboardService(), swSvc, themeSvc, settingsSvc);
            win.Show();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            var collapsedLayer = (FrameworkElement)win.FindName("CollapsedLayer");
            var expandedLayer = (FrameworkElement)win.FindName("ExpandedLayer");

            sm.RequestExpand();
            // Immediately after expansion starts, collapsed layer must not accept hit-testing
            Assert.False(collapsedLayer.IsHitTestVisible && expandedLayer.IsHitTestVisible);

            // If animating, clip rect X must be centered: (380 - clipW) / 2
            if (expandedLayer.Clip is System.Windows.Media.RectangleGeometry rg)
            {
                var expectedX = Math.Max(0.0, (expandedLayer.Width - rg.Rect.Width) * 0.5);
                Assert.Equal(expectedX, rg.Rect.X, 2);
            }

            win.SettleMotionImmediately();
            Assert.Null(expandedLayer.Clip);
            Assert.True(expandedLayer.IsHitTestVisible);
            Assert.False(collapsedLayer.IsHitTestVisible);

            win.Close();
        });
    }

    [Fact]
    public void MediaPlayerControl_ArtworkCrossfade_HandlesTrackChangeMissingAndCleanup()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var mediaSvc = new StubMediaService();
            var mediaVm = new MediaViewModel(mediaSvc);
            var control = new Moxi.App.Controls.MediaPlayerControl { DataContext = mediaVm };
            var host = new Window
            {
                Width = 400,
                Height = 260,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Content = control,
            };
            MotionBehavior.SetEffectiveMode(host, MotionMode.Full);
            host.Show();
            host.UpdateLayout();

            byte[] MakePng(byte r)
            {
                var dv = new System.Windows.Media.DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, 120, 220)), null, new Rect(0, 0, 32, 32));
                }
                var rtb = new System.Windows.Media.Imaging.RenderTargetBitmap(32, 32, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
                rtb.Render(dv);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(rtb));
                using var ms = new System.IO.MemoryStream();
                enc.Save(ms);
                return ms.ToArray();
            }

            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track A", "Artist", "App", MakePng(80), "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            host.UpdateLayout();

            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track B", "Artist", "App", MakePng(200), "#4361EE", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));

            var outgoing = (FrameworkElement)control.FindName("OutgoingArtworkBorder");
            var outgoingBrush = (System.Windows.Media.ImageBrush)control.FindName("OutgoingArtworkBrush");
            Assert.Equal(Visibility.Visible, outgoing.Visibility);
            Assert.NotNull(outgoingBrush.ImageSource);

            // Missing artwork settles cleanly without leaving stale outgoing bitmap
            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Track C", "Artist", "App", null, "#4361EE", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            Assert.Equal(Visibility.Collapsed, outgoing.Visibility);
            Assert.Null(outgoingBrush.ImageSource);

            host.Close();
        });
    }

    [Fact]
    public void HiddenStartup_DoesNotFlash_RestoresAndShutsDownCleanly()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore(new MoxiSettings
            {
                Behavior = new BehaviorSettings { StartHiddenInTray = true },
            }));
            var winSvc = new StubWindowService();
            var themeSvc = new ThemeService();
            var sm = new NotchStateMachine();
            var vm = new NotchViewModel(
                sm, winSvc, settingsSvc,
                new MediaViewModel(new StubMediaService()),
                new ClipboardViewModel(new StubClipboardService(), new ClipboardHistory()),
                new ShelfViewModel(new FileShelf(), new StubShellService()),
                new NotesViewModel(new NoteBook(), new StubNoteStore()),
                new TimerViewModel(new FocusTimerEngine(), new StubTimerStore()),
                new CalendarViewModel(settingsSvc),
                new SystemMonitorViewModel(new StubMonitorProvider()));
            var swSvc = new SettingsWindowService(settingsSvc, themeSvc, vm.Clipboard, windowService: winSvc);
            using var tray = new TrayIconService();
            using var hk = new GlobalHotkeyService();
            using var pw = new DisplayPowerMonitor();

            var mainWin = new MainWindow(vm, winSvc, tray, hk, pw, new StubClipboardService(), swSvc, themeSvc, settingsSvc);
            _ = new System.Windows.Interop.WindowInteropHelper(mainWin).EnsureHandle();
            mainWin.EnsureInitializedAsync().GetAwaiter().GetResult();

            // Hidden startup must keep window hidden with zero active animation
            Assert.False(mainWin.IsVisible);
            Assert.Equal(0, mainWin.GetMotionStats().Outstanding);

            // Simulate tray restore -> visible, expandable, then graceful shutdown settles cleanly
            mainWin.Show();
            Assert.True(mainWin.IsVisible);
            sm.RequestExpand();
            vm.ActiveTab = NotchTab.Calendar;
            mainWin.Close();
            Assert.Equal(0, mainWin.GetMotionStats().Outstanding);
        });
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _s;
        public InMemorySettingsStore(MoxiSettings? initial = null) => _s = initial ?? new();
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public Task SaveAsync(MoxiSettings s, CancellationToken ct = default) { _s = s; return Task.CompletedTask; }
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        private bool _reduceMotion;
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public event EventHandler? ReducedMotionChanged;
        public IReadOnlyList<DisplayInfo> GetDisplays() => [new(@"\\.\DISPLAY1", true, 1920, 1080, 1, 1, 0, 0, 0, 0, 1920, 1032)];
        public bool ShouldReduceMotion() => _reduceMotion;
        public void SimulateReducedMotion(bool reduce)
        {
            _reduceMotion = reduce;
            ReducedMotionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class StubMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged { add { } remove { } }
        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions => [];
        public void RaiseSnapshot(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
        }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task TogglePlayPauseAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SkipNextAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SkipPreviousAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position, CancellationToken ct = default) => Task.CompletedTask;
        public Task SelectSessionAsync(string sessionId, CancellationToken ct = default) => Task.CompletedTask;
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
        public bool TrySetText(string text) => false;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public void Dispose() { }
    }

    private sealed class StubNoteStore : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken ct = default) => Task.FromResult(new NoteLoadResult([]));
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubTimerStore : IFocusTimerStore
    {
        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken ct = default) => Task.FromResult(new FocusTimerLoadResult(null));
        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class StubShellService : IShellFileService
    {
        public ShellPathMetadata? InspectPath(string path) => null;
        public bool RevealInExplorer(string fullPath) => false;
    }

    private sealed class StubMonitorProvider : ISystemMetricsProvider
    {
        public SystemMetricsSnapshot Sample() => SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow);
        public void ResetBaselines() { }
        public void Dispose() { }
    }
}
