using System.Windows;
using System.Windows.Controls;
using Moxi.App.Controls;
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
using Moxi.Core.Widgets;
using Moxi.Platform.Windows;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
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

            // Active media with ShowCollapsedMediaTitle=false (default) must hide title, clear Text/ToolTip/Automation, & keep 164 DIP width
            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Secret Song Title", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            win.SettleMotionImmediately();

            Assert.Equal(Visibility.Collapsed, titleBlock.Visibility);
            Assert.Equal(string.Empty, titleBlock.Text);
            Assert.Null(titleBlock.ToolTip);
            Assert.Equal("Active media", System.Windows.Automation.AutomationProperties.GetName(titleBlock));
            Assert.Equal(string.Empty, System.Windows.Automation.AutomationProperties.GetHelpText(titleBlock));
            Assert.Equal(Visibility.Visible, privateClock.Visibility);
            Assert.Equal(164, collapsedLayer.Width);

            // Enabling ShowCollapsedMediaTitle expands collapsed width to 244 DIP and shows title
            settingsSvc.UpdateAsync(s => s with { Appearance = s.Appearance with { ShowCollapsedMediaTitle = true } }).GetAwaiter().GetResult();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            win.SettleMotionImmediately();

            Assert.Equal(Visibility.Visible, titleBlock.Visibility);
            Assert.Equal("Secret Song Title", titleBlock.Text);
            Assert.Equal("Secret Song Title", titleBlock.ToolTip);
            Assert.Equal("Secret Song Title", System.Windows.Automation.AutomationProperties.GetName(titleBlock));
            Assert.Equal(244, collapsedLayer.Width);

            // Metadata-only title update (Track A -> Track B) updates Text & ToolTip without navigating or resizing
            vm.ActiveTab = NotchTab.Home;
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var statsBeforeTitleSwap = win.GetMotionStats();
            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Updated Track B", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Assert.Equal("Updated Track B", titleBlock.Text);
            Assert.Equal("Updated Track B", titleBlock.ToolTip);
            Assert.Equal(NotchTab.Home, vm.ActiveTab);
            Assert.Equal(statsBeforeTitleSwap.Requested, win.GetMotionStats().Requested);

            // Disabling ShowCollapsedMediaTitle clears Text/ToolTip/Automation immediately
            settingsSvc.UpdateAsync(s => s with { Appearance = s.Appearance with { ShowCollapsedMediaTitle = false } }).GetAwaiter().GetResult();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            win.SettleMotionImmediately();

            Assert.Equal(string.Empty, titleBlock.Text);
            Assert.Null(titleBlock.ToolTip);
            Assert.Equal("Active media", System.Windows.Automation.AutomationProperties.GetName(titleBlock));

            // Expanding to Home shows SingleMediaCard and isolates quick-action clicks from card navigation
            sm.RequestExpand();
            win.SettleMotionImmediately();
            vm.ActiveTab = NotchTab.Home;
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var home = (Moxi.App.Controls.HomeWidgetControl)win.FindName("ExpandedClockContent");
            var singleMediaCard = (FrameworkElement)home.FindName("SingleMediaCard");
            var playBtn = (Button)home.FindName("SingleMediaPlayButton");
            Assert.Equal(Visibility.Visible, singleMediaCard.Visibility);

            playBtn.Command?.Execute(playBtn.CommandParameter);
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(1, mediaSvc.TogglePlayPauseCalls);
            Assert.Equal(NotchTab.Home, vm.ActiveTab);
            Assert.True(sm.IsExpandedOrExpanding);

            // Runtime widget hiding hides SingleMediaCard immediately without stopping mediaSvc
            settingsSvc.UpdateAsync(s =>
            {
                var (_, hiddenMedia) = Moxi.Core.Widgets.WidgetNavigationPolicy.TryMoveToPlacement(
                    s.Widgets, Moxi.Core.Widgets.WidgetLayoutSettings.MediaWidgetId, Moxi.Core.Widgets.WidgetPlacement.Hidden);
                return s with { Widgets = hiddenMedia };
            }).GetAwaiter().GetResult();
            win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Assert.Equal(Visibility.Collapsed, singleMediaCard.Visibility);
            Assert.True(vm.Media.HasActiveMedia);

            // Adaptive media change mid-collapse must preserve Collapsing state (not hijack into resize-only)
            sm.RequestCollapse(force: true);
            Assert.Equal(NotchState.Collapsing, sm.CurrentState);
            mediaSvc.RaiseSnapshot(MediaSessionSnapshot.Empty);
            Assert.Equal(NotchState.Collapsing, sm.CurrentState);
            win.SettleMotionImmediately();
            Assert.Equal(NotchState.Collapsed, sm.CurrentState);
            Assert.Equal(0, win.GetMotionStats().Outstanding);

            // More menu includes leading vector icons on items
            var navMore = (Button)win.FindName("NavMoreButton");
            navMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var moreMenu = (ContextMenu)win.FindName("MoreWidgetsMenu");
            Assert.True(moreMenu.Items.Count > 0);
            var firstMenuItem = Assert.IsType<MenuItem>(moreMenu.Items[0]);
            Assert.NotNull(firstMenuItem.Icon);
            moreMenu.IsOpen = false;

            // Narrow mixed-DPI monitor (378px @ 1.5x = 252 DIP -> 220 DIP body capacity) clamps 244 DIP media title to 220 DIP
            winSvc.Displays = [new(@"\\.\DISPLAY1", true, 378, 800, 1.5, 1.5, 0, 0, 0, 0, 378, 760)];
            winSvc.RaiseDisplayChanged();
            settingsSvc.UpdateAsync(s => s with { Appearance = s.Appearance with { ShowCollapsedMediaTitle = true } }).GetAwaiter().GetResult();
            mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                new MediaTrack("Long Title On Narrow HiDPI", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                new MediaCapabilities(true, true, true, true)));
            win.SettleMotionImmediately();
            Assert.Equal(220, collapsedLayer.Width);

            win.Close();
        });
    }

    [Fact]
    public async Task AppearanceSettings_ShowCollapsedMediaTitle_FailedSaveAndDiscardRestoresCommittedValue()
    {
        var store = new FailingSaveSettingsStore();
        var svc = new MoxiSettingsService(store);
        await svc.EnsureLoadedAsync();

        var vm = new AppearanceSettingsViewModel(svc, TimeSpan.FromMilliseconds(1), uiDispatch: a => a());
        Assert.False(vm.ShowCollapsedMediaTitle);

        store.FailSaves = true;
        vm.ShowCollapsedMediaTitle = true;
        Assert.False(await vm.FlushPendingAsync());
        Assert.True(vm.HasSaveError);

        vm.DiscardPendingChanges();
        Assert.False(vm.ShowCollapsedMediaTitle);
        Assert.False(svc.Current.Appearance.ShowCollapsedMediaTitle);
    }

    private sealed class FailingSaveSettingsStore : ISettingsStore
    {
        private MoxiSettings _s = new();
        public bool FailSaves { get; set; }
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public Task SaveAsync(MoxiSettings s, CancellationToken ct = default)
        {
            if (FailSaves)
            {
                throw new InvalidOperationException("Simulated disk error");
            }

            _s = s;
            return Task.CompletedTask;
        }
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _s = new();
        public Task<MoxiSettings> LoadAsync(CancellationToken ct = default) => Task.FromResult(_s);
        public Task SaveAsync(MoxiSettings s, CancellationToken ct = default) { _s = s; return Task.CompletedTask; }
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        public IReadOnlyList<DisplayInfo> Displays { get; set; } = [new(@"\\.\DISPLAY1", true, 1920, 1080, 1, 1, 0, 0, 0, 0, 1920, 1032)];
        public event EventHandler? DisplaySettingsChanged;
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => Displays;
        public bool ShouldReduceMotion() => false;
        public void RaiseDisplayChanged() => DisplaySettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class StubMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged { add { } remove { } }
        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = MediaSessionSnapshot.Empty;
        public IReadOnlyList<MediaSessionSummary> AvailableSessions => [];
        public int TogglePlayPauseCalls { get; private set; }
        public void RaiseSnapshot(MediaSessionSnapshot snapshot)
        {
            CurrentSnapshot = snapshot;
            SnapshotChanged?.Invoke(this, snapshot);
        }
        public Task InitializeAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task TogglePlayPauseAsync(CancellationToken ct = default) { TogglePlayPauseCalls++; return Task.CompletedTask; }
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

    [Fact]
    public void MainWindow_Calendar_PrimaryAndMoreNavigation_HideRestore_AndStatePreservation()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
            settingsSvc.EnsureLoadedAsync().GetAwaiter().GetResult();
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

            try
            {
                // 1. Expand notch and open More popup -> Calendar is in More by default
                sm.RequestExpand();
                win.SettleMotionImmediately();

                var navMore = (Button)win.FindName("NavMoreButton");
                var moreMenu = (ContextMenu)win.FindName("MoreWidgetsMenu");
                var primaryPanel = (StackPanel)win.FindName("PrimaryNavPanel");
                var calPanel = (CalendarControl)win.FindName("CalendarPanel");

                navMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                var calMenuItem = moreMenu.Items.OfType<MenuItem>().FirstOrDefault(m => string.Equals(m.Header?.ToString(), "Calendar", StringComparison.Ordinal));
                Assert.NotNull(calMenuItem);

                // 2. Open Calendar through actual More popup
                calMenuItem!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                moreMenu.IsOpen = false;
                win.SettleMotionImmediately();
                Assert.Equal(NotchTab.Calendar, vm.ActiveTab);
                Assert.Equal(Visibility.Visible, calPanel.Visibility);

                // 3. Select a non-today date, navigate away to Home, and return -> selection preserved
                vm.Calendar.MoveSelectionDays(3);
                var chosenDate = vm.Calendar.SelectedDate;
                vm.ActiveTab = NotchTab.Home;
                win.SettleMotionImmediately();
                Assert.Equal(Visibility.Collapsed, calPanel.Visibility);

                vm.ActiveTab = NotchTab.Calendar;
                win.SettleMotionImmediately();
                Assert.Equal(chosenDate, vm.Calendar.SelectedDate);
                Assert.Equal(Visibility.Visible, calPanel.Visibility);

                // 4. Media change while Calendar is active does NOT auto-switch away from Calendar
                mediaSvc.RaiseSnapshot(new MediaSessionSnapshot("s1", MediaPlaybackState.Playing,
                    new MediaTrack("Track", "Artist", "Spotify", null, "#7A97FF", TimeSpan.FromMinutes(3), TimeSpan.Zero, DateTimeOffset.UtcNow),
                    new MediaCapabilities(true, true, true, true)));
                win.SettleMotionImmediately();
                Assert.Equal(NotchTab.Calendar, vm.ActiveTab);

                // 5. Move Notes to More (making room in Primary) and Calendar to Primary via settings -> appears in PrimaryNavPanel
                var (_, lessPrimary) = WidgetNavigationPolicy.TryMoveToPlacement(
                    settingsSvc.Current.Widgets,
                    WidgetLayoutSettings.NotesWidgetId,
                    WidgetPlacement.More);
                var (moveOutcome, movedLayout) = WidgetNavigationPolicy.TryMoveToPlacement(
                    lessPrimary,
                    Moxi.Widgets.Calendar.CalendarWidgetDescriptor.WidgetId,
                    WidgetPlacement.Primary);
                Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, moveOutcome);
                settingsSvc.UpdateAsync(s => s with { Widgets = movedLayout }).GetAwaiter().GetResult();
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Contains(primaryPanel.Children.OfType<Button>(), b => string.Equals(b.ToolTip as string, "Calendar", StringComparison.Ordinal));

                // 6. Hide Calendar widget -> removed from Primary and More
                var (_, hiddenLayout) = WidgetNavigationPolicy.TryMoveToPlacement(
                    settingsSvc.Current.Widgets,
                    Moxi.Widgets.Calendar.CalendarWidgetDescriptor.WidgetId,
                    WidgetPlacement.Hidden);
                settingsSvc.UpdateAsync(s => s with { Widgets = hiddenLayout }).GetAwaiter().GetResult();
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.DoesNotContain(primaryPanel.Children.OfType<Button>(), b => string.Equals(b.ToolTip as string, "Calendar", StringComparison.Ordinal));

                // 7. Restore Calendar widget to More -> reappears in More popup
                var (_, restoredLayout) = WidgetNavigationPolicy.TryMoveToPlacement(
                    settingsSvc.Current.Widgets,
                    Moxi.Widgets.Calendar.CalendarWidgetDescriptor.WidgetId,
                    WidgetPlacement.More);
                settingsSvc.UpdateAsync(s => s with { Widgets = restoredLayout }).GetAwaiter().GetResult();
                navMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(moreMenu.Items.OfType<MenuItem>(), m => string.Equals(m.Header?.ToString(), "Calendar", StringComparison.Ordinal));
                moreMenu.IsOpen = false;
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_SystemMonitor_PrimaryAndMoreNavigation_HideRestore_AndSamplingLifecycle()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
            settingsSvc.EnsureLoadedAsync().GetAwaiter().GetResult();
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

            try
            {
                // 1. Collapsed/Home -> System Monitor sampling is inactive
                Assert.False(vm.Monitor.IsSamplingActive);

                // 2. Expand notch and open System Monitor via More popup
                sm.RequestExpand();
                win.SettleMotionImmediately();

                var navMore = (Button)win.FindName("NavMoreButton");
                var moreMenu = (ContextMenu)win.FindName("MoreWidgetsMenu");
                var primaryPanel = (StackPanel)win.FindName("PrimaryNavPanel");
                var monitorPanel = (SystemMonitorControl)win.FindName("MonitorPanel");

                navMore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var monMenuItem = moreMenu.Items.OfType<MenuItem>().FirstOrDefault(m => string.Equals(m.Header?.ToString(), "System Monitor", StringComparison.Ordinal));
                Assert.NotNull(monMenuItem);

                monMenuItem!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                moreMenu.IsOpen = false;
                win.SettleMotionImmediately();

                Assert.Equal(NotchTab.Monitor, vm.ActiveTab);
                Assert.Equal(Visibility.Visible, monitorPanel.Visibility);
                Assert.True(vm.Monitor.IsSamplingActive);

                // 3. Switch away to Home -> sampling stops immediately
                vm.ActiveTab = NotchTab.Home;
                win.SettleMotionImmediately();
                Assert.Equal(Visibility.Collapsed, monitorPanel.Visibility);
                Assert.False(vm.Monitor.IsSamplingActive);

                // 4. Move Notes to More and System Monitor to Primary -> appears in PrimaryNavPanel
                var (_, lessPrimary) = WidgetNavigationPolicy.TryMoveToPlacement(
                    settingsSvc.Current.Widgets,
                    WidgetLayoutSettings.NotesWidgetId,
                    WidgetPlacement.More);
                var (moveOutcome, movedLayout) = WidgetNavigationPolicy.TryMoveToPlacement(
                    lessPrimary,
                    Moxi.Widgets.Monitoring.SystemMonitorWidgetDescriptor.WidgetId,
                    WidgetPlacement.Primary);
                Assert.Equal(WidgetNavigationPolicy.MoveOutcome.Applied, moveOutcome);
                settingsSvc.UpdateAsync(s => s with { Widgets = movedLayout }).GetAwaiter().GetResult();
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.Contains(primaryPanel.Children.OfType<Button>(), b => string.Equals(b.ToolTip as string, "System Monitor", StringComparison.Ordinal));

                // 5. Hide System Monitor -> removed from Primary
                var (_, hiddenLayout) = WidgetNavigationPolicy.TryMoveToPlacement(
                    settingsSvc.Current.Widgets,
                    Moxi.Widgets.Monitoring.SystemMonitorWidgetDescriptor.WidgetId,
                    WidgetPlacement.Hidden);
                settingsSvc.UpdateAsync(s => s with { Widgets = hiddenLayout }).GetAwaiter().GetResult();
                win.Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

                Assert.DoesNotContain(primaryPanel.Children.OfType<Button>(), b => string.Equals(b.ToolTip as string, "System Monitor", StringComparison.Ordinal));
            }
            finally
            {
                win.Close();
            }
        });
    }
}
