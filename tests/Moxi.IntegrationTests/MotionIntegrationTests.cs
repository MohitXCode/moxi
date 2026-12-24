using System.Windows;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.Views;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Monitoring;
using Moxi.Core.Notch;
using Moxi.Core.Notes;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Timer;
using Moxi.Platform.Windows;
using Xunit;

namespace Moxi.IntegrationTests;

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

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _s = new();
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public Task SaveAsync(MoxiSettings s, CancellationToken ct = default) { _s = s; return Task.CompletedTask; }
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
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
