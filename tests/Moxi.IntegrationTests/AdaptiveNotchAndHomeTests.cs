using System.Windows;
using System.Windows.Controls;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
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

public sealed class AdaptiveNotchAndHomeTests
{
    [Fact]
    public async Task AppearanceSettings_ShowCollapsedMediaTitle_PersistsAndResetsToFalse()
    {
        var store = new InMemorySettingsStore();
        var svc = new MoxiSettingsService(store);
        await svc.EnsureLoadedAsync();

        var vm = new AppearanceSettingsViewModel(svc, TimeSpan.FromMilliseconds(1), uiDispatch: a => a());
        Assert.False(vm.ShowCollapsedMediaTitle);

        vm.ShowCollapsedMediaTitle = true;
        Assert.True(await vm.FlushPendingAsync());
        Assert.True(svc.Current.Appearance.ShowCollapsedMediaTitle);

        await vm.ConfirmResetAppearanceCommand.ExecuteAsync(null);
        Assert.False(vm.ShowCollapsedMediaTitle);
        Assert.False(svc.Current.Appearance.ShowCollapsedMediaTitle);
    }

    [Fact]
    public void MainWindow_CollapsedMediaTitlePrivacy_AdaptiveWidth_AndHomeQuickActions()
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

            var win = new MainWindow(vm, winSvc, tray, hk, pw, new StubClipboardService(), swSvc, themeSvc, settingsSvc);
            win.Show();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            var titleBlock = (TextBlock)win.FindName("CollapsedMediaTitleText");
            var privateClock = (TextBlock)win.FindName("CollapsedMediaPrivateClock");
            var collapsedLayer = (FrameworkElement)win.FindName("CollapsedLayer");

            // Active media with ShowCollapsedMediaTitle=false (default) must hide title & keep 164 DIP width
            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Secret Song Title", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            win.SettleMotionImmediately();

            Assert.Equal(Visibility.Collapsed, titleBlock.Visibility);
            Assert.Null(titleBlock.ToolTip);
            Assert.Equal(Visibility.Visible, privateClock.Visibility);
            Assert.Equal(164, collapsedLayer.Width);

            // Enabling ShowCollapsedMediaTitle expands collapsed width to 244 DIP and shows title
            settingsSvc.UpdateAsync(s => s with { Appearance = s.Appearance with { ShowCollapsedMediaTitle = true } }).GetAwaiter().GetResult();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            win.SettleMotionImmediately();

            Assert.Equal(Visibility.Visible, titleBlock.Visibility);
            Assert.Equal("Secret Song Title", titleBlock.ToolTip);
            Assert.Equal(244, collapsedLayer.Width);

            // Expanding to Home shows SingleMediaCard and respects OpenMediaRequested
            sm.RequestExpand();
            win.SettleMotionImmediately();
            var home = (Moxi.App.Controls.HomeWidgetControl)win.FindName("ExpandedClockContent");
            var singleMediaCard = (FrameworkElement)home.FindName("SingleMediaCard");
            Assert.Equal(Visibility.Visible, singleMediaCard.Visibility);

            // More menu includes leading vector icons on items
            var navMore = (Button)win.FindName("NavMoreButton");
            navMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var moreMenu = (ContextMenu)win.FindName("MoreWidgetsMenu");
            Assert.True(moreMenu.Items.Count > 0);
            var firstMenuItem = Assert.IsType<MenuItem>(moreMenu.Items[0]);
            Assert.NotNull(firstMenuItem.Icon);
            moreMenu.IsOpen = false;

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
