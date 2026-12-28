using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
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

public sealed class WidgetManagementInteractionTests
{
    private static readonly string[] ExternalDropPaths = [@"C:\temp\a.txt"];

    private sealed class CountingSettingsStore : ISettingsStore
    {
        private MoxiSettings _settings;

        public CountingSettingsStore(MoxiSettings? initial = null)
        {
            _settings = initial ?? new MoxiSettings();
        }

        public int SaveCount { get; private set; }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_settings);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            SaveCount++;
            _settings = settings;
            return Task.CompletedTask;
        }
    }

    private static void EnsureAppResources()
    {
        if (Application.Current is null)
        {
            _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        }

        var resources = Application.Current!.Resources;
        if (!resources.Contains("SettingsWindowBgBrush"))
        {
            string[] themeFiles = ["Colors.xaml", "Typography.xaml", "Spacing.xaml", "Dimensions.xaml", "Animations.xaml", "Controls.xaml", "Settings.xaml"];
            foreach (var file in themeFiles)
            {
                resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri($"pack://application:,,,/Moxi;component/Themes/{file}", UriKind.Absolute),
                });
            }
        }
    }

    private static (SettingsWindow Window, SettingsViewModel ViewModel, MoxiSettingsService Service, CountingSettingsStore Store) CreateSettingsWindow(MoxiSettings? initial = null)
    {
        EnsureAppResources();
        var store = new CountingSettingsStore(initial);
        var service = new MoxiSettingsService(store);
        service.LoadAsync().GetAwaiter().GetResult();
        var vm = new SettingsViewModel(service, TimeSpan.FromMilliseconds(20), static a => a());
        var window = new SettingsWindow(vm, _ => { });
        window.Width = 780;
        window.Height = 560;
        window.Show();
        vm.SelectedSection = SettingsSectionId.Widgets;
        Pump(window.Dispatcher);
        window.UpdateLayout();
        return (window, vm, service, store);
    }

    private static void Pump(System.Windows.Threading.Dispatcher dispatcher)
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => frame.Continue = false));
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    private static Button GetRowButton(ItemsControl list, string widgetId, string buttonName)
    {
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.Items[i] is WidgetLayoutItemViewModel item
                && string.Equals(item.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase))
            {
                var cp = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(i);
                cp.ApplyTemplate();
                return (Button)cp.ContentTemplate.FindName(buttonName, cp);
            }
        }

        throw new InvalidOperationException($"Widget '{widgetId}' or button '{buttonName}' not found.");
    }

    private static void ClickButton(Button button)
    {
        var peer = new ButtonAutomationPeer(button);
        var invoke = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!;
        invoke.Invoke();
    }

    private static Grid GetRowGrid(ItemsControl list, string widgetId)
    {
        for (var i = 0; i < list.Items.Count; i++)
        {
            if (list.Items[i] is WidgetLayoutItemViewModel item
                && string.Equals(item.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase))
            {
                var cp = (ContentPresenter)list.ItemContainerGenerator.ContainerFromIndex(i);
                cp.ApplyTemplate();
                return (Grid)VisualTreeHelper.GetChild(cp, 0);
            }
        }

        throw new InvalidOperationException($"Widget row '{widgetId}' not found.");
    }

    private static DragEventArgs CreateDragEventArgs(RoutedEvent routedEvent, IDataObject data, DependencyObject target, Point position)
    {
        var ctor = typeof(DragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)[0];
        var args = (DragEventArgs)ctor.Invoke([data, DragDropKeyStates.LeftMouseButton, DragDropEffects.Move, target, position]);
        args.RoutedEvent = routedEvent;
        return args;
    }

    private static QueryContinueDragEventArgs CreateQueryContinueDragEventArgs(bool escapePressed)
    {
        var ctor = typeof(QueryContinueDragEventArgs).GetConstructors(BindingFlags.NonPublic | BindingFlags.Instance)[0];
        var args = (QueryContinueDragEventArgs)ctor.Invoke([escapePressed, DragDropKeyStates.None]);
        args.RoutedEvent = DragDrop.QueryContinueDragEvent;
        return args;
    }

    private static void SetActiveDragSession(SettingsWindow window, string? widgetId, long layoutVersion)
    {
        typeof(SettingsWindow).GetField("_activeInternalDragWidgetId", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, widgetId);
        typeof(SettingsWindow).GetField("_activeInternalDragLayoutVersion", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, layoutVersion);
    }

    private static Border? GetActiveInsertionLine(SettingsWindow window) =>
        (Border?)typeof(SettingsWindow).GetField("_activeInsertionLine", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window);

    [Fact]
    public void RowActionActivation_PreservesSameActionFocus_AndFallsBackAtGroupBoundaries()
    {
        AccessibilityTests.RunSta(() =>
        {
            var (window, vm, service, _) = CreateSettingsWindow();
            try
            {
                // Media is at Primary index 1 (below Home). MoveDown twice -> index 2, then index 3 (bottom of Primary).
                var moveDown = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveDownButton");
                moveDown.Focus();
                ClickButton(moveDown);
                Pump(window.Dispatcher);

                // Focus must remain on MoveDownButton after first move!
                Assert.Same(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveDownButton"), Keyboard.FocusedElement);
                Assert.Equal(2, vm.Widgets.PrimaryItems.ToList().FindIndex(i => i.WidgetId == WidgetLayoutSettings.MediaWidgetId));

                // Second MoveDown reaches bottom of Primary -> MoveDown is disabled, so focus falls back to MoveUpButton (not HideButton).
                var moveDown2 = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveDownButton");
                ClickButton(moveDown2);
                Pump(window.Dispatcher);

                Assert.Equal(3, vm.Widgets.PrimaryItems.ToList().FindIndex(i => i.WidgetId == WidgetLayoutSettings.MediaWidgetId));
                Assert.Same(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton"), Keyboard.FocusedElement);

                // MoveUp twice -> reaches index 1 (top movable position under Home) -> falls back to MoveDownButton.
                ClickButton(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton"));
                Pump(window.Dispatcher);
                Assert.Same(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton"), Keyboard.FocusedElement);

                ClickButton(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton"));
                Pump(window.Dispatcher);
                Assert.Same(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveDownButton"), Keyboard.FocusedElement);

                // Hide -> focus moves to RestoreButton in HiddenWidgetsList.
                var hideBtn = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "HideButton");
                hideBtn.Focus();
                ClickButton(hideBtn);
                Pump(window.Dispatcher);
                Assert.Same(GetRowButton(window.HiddenWidgetsList, WidgetLayoutSettings.MediaWidgetId, "RestoreButton"), Keyboard.FocusedElement);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                Pump(window.Dispatcher);
                vm.Dispose();
                service.Dispose();
            }
        });
    }

    [Fact]
    public void FocusRestoration_IgnoresStaleCallbacks_SearchActivation_SectionSwitch_WindowClose_AndExternalFocus()
    {
        AccessibilityTests.RunSta(() =>
        {
            var (window, vm, service, _) = CreateSettingsWindow();
            try
            {
                // 1. User moves focus elsewhere (SearchBox) before queued restoration runs.
                var moveDown = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveDownButton");
                moveDown.Focus();
                ClickButton(moveDown);
                window.SearchBox.Focus();
                Pump(window.Dispatcher);
                Assert.Same(window.SearchBox, Keyboard.FocusedElement);

                // 2. Search activation before queued callback executes.
                var moveUp = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton");
                moveUp.Focus();
                ClickButton(moveUp);
                vm.SearchText = "theme";
                Pump(window.Dispatcher);
                Assert.NotSame(GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton"), Keyboard.FocusedElement);
                vm.SearchText = string.Empty;
                Pump(window.Dispatcher);

                // 3. Section switch before queued callback executes.
                moveDown = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveDownButton");
                moveDown.Focus();
                ClickButton(moveDown);
                vm.SelectedSection = SettingsSectionId.General;
                Pump(window.Dispatcher);
                Assert.Equal(SettingsSectionId.General, vm.SelectedSection);

                // 4. Closing Settings during queued focus restoration does not throw or steal focus.
                vm.SelectedSection = SettingsSectionId.Widgets;
                Pump(window.Dispatcher);
                moveUp = GetRowButton(window.PrimaryWidgetsList, WidgetLayoutSettings.MediaWidgetId, "MoveUpButton");
                moveUp.Focus();
                ClickButton(moveUp);
                window.ForceCloseWithoutPrompt();
                Pump(window.Dispatcher);
            }
            finally
            {
                vm.Dispose();
                service.Dispose();
            }
        });
    }

    [Fact]
    public void DragLifecycle_ValidatesInternalSession_RejectsExternalAndStalePayloads_AndCleansUpOnEscape()
    {
        AccessibilityTests.RunSta(() =>
        {
            var (window, vm, service, store) = CreateSettingsWindow();
            try
            {
                var savesBefore = store.SaveCount;
                var calendarRow = GetRowGrid(window.MoreWidgetsList, WidgetLayoutSettings.CalendarWidgetId);
                var homeRow = GetRowGrid(window.PrimaryWidgetsList, WidgetLayoutSettings.HomeWidgetId);
                var timerRow = GetRowGrid(window.PrimaryWidgetsList, WidgetLayoutSettings.TimerWidgetId);

                // 1. External text / files / unsupported format / internal format without active session are all rejected.
                foreach (var badData in new IDataObject[]
                {
                    new DataObject(DataFormats.Text, "calendar"),
                    new DataObject(DataFormats.FileDrop, ExternalDropPaths),
                    new DataObject("Custom.Format", "calendar"),
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, WidgetLayoutSettings.CalendarWidgetId), // no active session
                })
                {
                    var over = CreateDragEventArgs(DragDrop.DragOverEvent, badData, calendarRow, new Point(10, 4));
                    calendarRow.RaiseEvent(over);
                    Assert.Equal(DragDropEffects.None, over.Effects);

                    var drop = CreateDragEventArgs(DragDrop.DropEvent, badData, calendarRow, new Point(10, 4));
                    calendarRow.RaiseEvent(drop);
                    Assert.Equal(DragDropEffects.None, drop.Effects);
                }
                Assert.Equal(savesBefore, store.SaveCount);

                // 2. Active session with unknown widget ID or missing source ID is rejected.
                SetActiveDragSession(window, "unknown-widget", vm.Widgets.LayoutVersion);
                var unknownDrop = CreateDragEventArgs(
                    DragDrop.DropEvent,
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, "unknown-widget"),
                    calendarRow,
                    new Point(10, 4));
                calendarRow.RaiseEvent(unknownDrop);
                Assert.Equal(DragDropEffects.None, unknownDrop.Effects);

                // 3. Primary full rejects cross-group drop into Primary; Home target is rejected.
                SetActiveDragSession(window, WidgetLayoutSettings.CalendarWidgetId, vm.Widgets.LayoutVersion);
                var fullOver = CreateDragEventArgs(
                    DragDrop.DragOverEvent,
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, WidgetLayoutSettings.CalendarWidgetId),
                    timerRow,
                    new Point(10, 4));
                timerRow.RaiseEvent(fullOver);
                Assert.Equal(DragDropEffects.None, fullOver.Effects);
                Assert.Null(GetActiveInsertionLine(window));

                var homeOver = CreateDragEventArgs(
                    DragDrop.DragOverEvent,
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, WidgetLayoutSettings.CalendarWidgetId),
                    homeRow,
                    new Point(10, 4));
                homeRow.RaiseEvent(homeOver);
                Assert.Equal(DragDropEffects.None, homeOver.Effects);

                // 4. Valid drag-over shows insertion indicator without committing; Escape cancels and cleans up.
                var shelfRow = GetRowGrid(window.MoreWidgetsList, WidgetLayoutSettings.ShelfWidgetId);
                var validOver = CreateDragEventArgs(
                    DragDrop.DragOverEvent,
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, WidgetLayoutSettings.CalendarWidgetId),
                    shelfRow,
                    new Point(10, 2));
                shelfRow.RaiseEvent(validOver);
                Assert.Equal(DragDropEffects.Move, validOver.Effects);
                Assert.NotNull(GetActiveInsertionLine(window));
                Assert.Equal(savesBefore, store.SaveCount);

                var dragHandle = calendarRow.Children.OfType<Border>().First(b => Grid.GetColumn(b) == 0 && b.Cursor == Cursors.SizeNS);
                var esc = CreateQueryContinueDragEventArgs(escapePressed: true);
                dragHandle.RaiseEvent(esc);
                Assert.Equal(DragAction.Cancel, esc.Action);
                Assert.Null(GetActiveInsertionLine(window));

                // 5. Stale drag payload (layout changed mid-drag) is rejected.
                SetActiveDragSession(window, WidgetLayoutSettings.CalendarWidgetId, vm.Widgets.LayoutVersion);
                vm.Widgets.MoveUpCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
                Pump(window.Dispatcher);
                var staleDrop = CreateDragEventArgs(
                    DragDrop.DropEvent,
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, WidgetLayoutSettings.CalendarWidgetId),
                    shelfRow,
                    new Point(10, 2));
                shelfRow.RaiseEvent(staleDrop);
                Assert.Equal(DragDropEffects.None, staleDrop.Effects);

                // 6. Valid drop into empty Hidden group persists once; duplicate no-op drop does not write.
                SetActiveDragSession(window, WidgetLayoutSettings.CalendarWidgetId, vm.Widgets.LayoutVersion);
                var hiddenDrop = CreateDragEventArgs(
                    DragDrop.DropEvent,
                    new DataObject(WidgetsSettingsViewModel.DragDataFormat, WidgetLayoutSettings.CalendarWidgetId),
                    window.HiddenWidgetsGroup,
                    new Point(10, 10));
                window.HiddenWidgetsGroup.RaiseEvent(hiddenDrop);
                Assert.Equal(DragDropEffects.Move, hiddenDrop.Effects);
                Assert.True(vm.Widgets.FlushPendingAsync().GetAwaiter().GetResult());
                Assert.Equal(WidgetPlacement.Hidden, WidgetLayoutValidator.GetPlacement(service.Current.Widgets, WidgetLayoutSettings.CalendarWidgetId));

                var savesAfterHide = store.SaveCount;
                Assert.False(vm.Widgets.TryReorderOrMove(WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Hidden));
                Assert.Equal(savesAfterHide, store.SaveCount);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                Pump(window.Dispatcher);
                vm.Dispose();
                service.Dispose();
            }
        });
    }

    [Fact]
    public async Task RepeatedAccessibilityAnnouncements_EmitDistinctPlacementAndPositionForConsecutiveMoves()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new WidgetsSettingsViewModel(service, static a => a());

        var raised = new List<string>();
        vm.AnnouncementRaised += (_, msg) => raised.Add(msg);

        vm.MoveDownCommand.Execute(WidgetLayoutSettings.MediaWidgetId);
        vm.MoveDownCommand.Execute(WidgetLayoutSettings.MediaWidgetId);

        Assert.Equal(2, raised.Count);
        Assert.Contains("position 3 of 4", raised[0], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("position 4 of 4", raised[1], StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(raised[0], raised[1]);
    }

    [Fact]
    public void MainWindow_NavigationAndMoreMenu_SynchronizeWithSettingsPreview_AndShutdownFlushesPendingWidgets()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new CountingSettingsStore();
            using var settingsSvc = new MoxiSettingsService(store);
            settingsSvc.LoadAsync().GetAwaiter().GetResult();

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
            try
            {
                mainWin.Show();
                Pump(mainWin.Dispatcher);

                // Open real SettingsWindow and make layout changes: move Timer to More, promote Calendar to Primary.
                var settingsWin = swSvc.Show(SettingsSectionId.Widgets);
                Pump(mainWin.Dispatcher);

                var settingsVm = settingsWin.ViewModel.Widgets;
                settingsVm.MoveToMoreCommand.Execute(WidgetLayoutSettings.TimerWidgetId);
                settingsVm.MoveToPrimaryCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
                Assert.True(settingsVm.FlushPendingAsync().GetAwaiter().GetResult());
                Pump(mainWin.Dispatcher);

                // Verify production Primary items and More items match Settings preview.
                var prodPrimary = NotchNavigationCatalog.GetGroup(settingsSvc.Current.Widgets, WidgetPlacement.Primary);
                var prodMore = NotchNavigationCatalog.GetGroup(settingsSvc.Current.Widgets, WidgetPlacement.More);
                Assert.Equal(settingsVm.PrimaryItems.Select(i => i.WidgetId), prodPrimary.Select(i => i.WidgetId));
                Assert.Equal(settingsVm.MoreItems.Select(i => i.WidgetId), prodMore.Select(i => i.WidgetId));

                // Open More menu in MainWindow and verify items + permanent Settings entry.
                var moreBtn = (Button)mainWin.FindName("NavMoreButton");
                moreBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Pump(mainWin.Dispatcher);

                var moreMenu = (ContextMenu)mainWin.FindName("MoreWidgetsMenu");
                var menuWidgetIds = moreMenu.Items.OfType<MenuItem>()
                    .Where(m => m.Tag is NotchNavigationItem)
                    .Select(m => ((NotchNavigationItem)m.Tag).WidgetId)
                    .ToList();
                Assert.Equal(prodMore.Select(i => i.WidgetId), menuWidgetIds);
                Assert.Contains(moreMenu.Items.OfType<MenuItem>(), m => string.Equals(m.Header?.ToString(), "Settings…", StringComparison.Ordinal));
                moreMenu.IsOpen = false;

                // Hiding active tab falls back to Home.
                vm.ActiveTab = NotchTab.Calendar;
                settingsVm.HideWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
                Assert.True(settingsVm.FlushPendingAsync().GetAwaiter().GetResult());
                Pump(mainWin.Dispatcher);
                Assert.Equal(NotchTab.Home, vm.ActiveTab);

                // Queue another pending widget change and verify graceful shutdown flushes it.
                settingsVm.RestoreWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
                var exitTask = mainWin.ExitApplicationCoreAsync(shutdownApplication: false);
                var exitFrame = new System.Windows.Threading.DispatcherFrame();
                _ = exitTask.ContinueWith(_ => mainWin.Dispatcher.BeginInvoke(() => exitFrame.Continue = false), TaskScheduler.Default);
                System.Windows.Threading.Dispatcher.PushFrame(exitFrame);
                Assert.True(exitTask.GetAwaiter().GetResult());
                Assert.Equal(WidgetPlacement.More, WidgetLayoutValidator.GetPlacement(settingsSvc.Current.Widgets, WidgetLayoutSettings.CalendarWidgetId));
            }
            finally
            {
                swSvc.CloseIfOpen();
                if (mainWin.IsLoaded)
                {
                    mainWin.Close();
                }

                Pump(mainWin.Dispatcher);
            }
        });
    }

    private sealed class StubWindowService : IPlatformWindowService
    {
        public IReadOnlyList<DisplayInfo> Displays { get; set; } = [new(@"\\.\DISPLAY1", true, 1920, 1080, 1, 1, 0, 0, 0, 0, 1920, 1032)];
        public event EventHandler? DisplaySettingsChanged { add { } remove { } }
        public event EventHandler? SystemSuspended { add { } remove { } }
        public event EventHandler? SystemResumed { add { } remove { } }
        public event EventHandler? SessionLocked { add { } remove { } }
        public event EventHandler? SessionUnlocked { add { } remove { } }
        public IReadOnlyList<DisplayInfo> GetDisplays() => Displays;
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
