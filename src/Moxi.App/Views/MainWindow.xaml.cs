using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Motion;
using Moxi.Core.Notch;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Shortcuts;
using Moxi.Core.Widgets;
using Moxi.Platform.Windows;
using Moxi.Platform.Windows.Clipboard;
using Moxi.Platform.Windows.Shortcuts;

namespace Moxi.App.Views;

public partial class MainWindow : Window
{
    private const double HostWidthDip = NotchGeometrySpec.DefaultHostWidthDip;
    private const double HostHeightDip = NotchGeometrySpec.DefaultHostHeightDip;

    private const double CollapsedWidth = NotchGeometrySpec.DefaultCollapsedWidth;
    private const double CollapsedHeight = NotchGeometrySpec.DefaultCollapsedHeight;
    private const double CollapsedRadius = NotchGeometrySpec.DefaultCollapsedRadius;

    private const double ExpandedWidth = NotchGeometrySpec.DefaultExpandedWidth;
    private const double ExpandedHeight = NotchGeometrySpec.DefaultExpandedHeight;
    private const double ClipboardExpandedHeight = NotchGeometrySpec.DefaultExpandedClipboardHeight;
    private const double ExpandedRadius = NotchGeometrySpec.DefaultExpandedRadius;

    private const double ShoulderWidth = NotchGeometrySpec.DefaultShoulderWidth;
    private const int HoverIntentDelayMs = 100;
    private const int MouseLeaveDelayMs = 350;
    private (double BodyWidth, double Height, double Radius)? _lastGeometryKey;

    private readonly NotchViewModel _viewModel;
    private readonly IPlatformWindowService _windowService;
    private readonly TrayIconService _trayIconService;
    private readonly GlobalHotkeyService _hotkeyService;
    private readonly DisplayPowerMonitor _displayPowerMonitor;
    private readonly IClipboardService _clipboardService;
    private readonly SettingsWindowService _settingsWindowService;
    private readonly ThemeService _themeService;
    private readonly MoxiSettingsService _settingsService;
    private readonly IShortcutRegistrationService? _shortcutService;
    private readonly IFullscreenService? _fullscreenService;
    private readonly VisibilityPolicy _visibilityPolicy = new();
    private string? _lastMonitorDeviceName;
    private bool _fullscreenMonitoringEnabled;
    private string? _lastPositionSignature;
    private bool _moreMenuDirty = true;
    private Task? _initializationTask;
    private CancellationTokenSource? _lifetimeCts;
    private bool _windowServicesAttached;

    private readonly DispatcherTimer _hoverIntentTimer;
    private readonly DispatcherTimer _mouseLeaveTimer;
    private readonly DispatcherTimer _dragLeaveTimer;
    private readonly DispatcherTimer _clockTimer;
    private readonly DispatcherTimer _mediaProgressTimer;
    private readonly DispatcherTimer _focusVisualTimer;
    private static readonly SineEase BarEase = CreateFrozenSineEase();
    private bool _barsAnimating;
    private bool _isSystemSuspended;
    private bool _isSessionLocked;
    private bool _isRepositioning;
    private uint _taskbarCreatedMessage;
    private System.Windows.Interop.HwndSource? _mainHwndSource;
    private readonly FileDragSession<NotchTab> _dragSession = new();

    private readonly Dictionary<NotchTab, Button> _primaryButtons = [];
    private readonly NotchNavigationCoordinator _navCoordinator = new();
    private string? _lastPrimaryLayoutSignature;
    private long _hideFallbackRevision;
    private NotchTab _lastAnimatedTab = NotchTab.Home;
    private UIElement? _lastAnimatedWidgetElement;

    private readonly NotchTransitionCoordinator _motion = new(CollapsedWidth, CollapsedHeight, CollapsedRadius);
    private readonly RectangleGeometry _expandedClipGeometry = new();
    private PathGeometry? _reusableNotchGeometry;
    private PathFigure? _reusableNotchFigure;
    private LineSegment? _segTop;
    private BezierSegment? _segRightShoulder;
    private LineSegment? _segRightWall;
    private ArcSegment? _segBottomRight;
    private LineSegment? _segBottom;
    private ArcSegment? _segBottomLeft;
    private LineSegment? _segLeftWall;
    private BezierSegment? _segLeftShoulder;
    private double _currentWidth = CollapsedWidth;
    private double _currentHeight = CollapsedHeight;
    private double _currentRadius = CollapsedRadius;
    private double _collapsedTargetWidth = CollapsedWidth;
    private double _availableCollapsedBodyWidth = NotchGeometrySpec.AdaptiveCombinedMaxWidth;
    private NotchTab? _lastNavStyledTab;
    private bool? _lastNavStyledHasMedia;
    private bool? _lastNavStyledIsOverflow;
    private string? _lastNavStyledLayoutSig;
    private bool _isPointerInside;
    private bool _isExiting;
    private bool _isShutdownInProgress;
    private bool _animating;
    private DateTime _lastHoverExpandUtc;
    private CancellationTokenSource? _sessionSwitcherRefreshCts;
    private long _sessionSwitcherGeneration;
    private long _openedSessionMenuGeneration;
    private string? _lastSessionMenuSignature;

    public MainWindow(
        NotchViewModel viewModel,
        IPlatformWindowService windowService,
        TrayIconService trayIconService,
        GlobalHotkeyService hotkeyService,
        DisplayPowerMonitor displayPowerMonitor,
        IClipboardService clipboardService,
        SettingsWindowService settingsWindowService,
        ThemeService themeService,
        MoxiSettingsService settingsService,
        IShortcutRegistrationService? shortcutService = null,
        IFullscreenService? fullscreenService = null)
    {
        _viewModel = viewModel;
        _windowService = windowService;
        _trayIconService = trayIconService;
        _hotkeyService = hotkeyService;
        _displayPowerMonitor = displayPowerMonitor;
        _clipboardService = clipboardService;
        _settingsWindowService = settingsWindowService;
        _themeService = themeService;
        _settingsService = settingsService;
        _shortcutService = shortcutService;
        _fullscreenService = fullscreenService;

        InitializeComponent();
        DataContext = _viewModel;
        MotionBehavior.SetEffectiveMode(this, _viewModel.EffectiveMotionMode);

        _hoverIntentTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(HoverIntentDelayMs) };
        _hoverIntentTimer.Tick += OnHoverIntentTick;

        _mouseLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MouseLeaveDelayMs) };
        _mouseLeaveTimer.Tick += OnMouseLeaveTick;

        _dragLeaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        _dragLeaveTimer.Tick += OnDragLeaveTick;

        _clockTimer = new DispatcherTimer();
        _clockTimer.Tick += OnClockTick;

        _mediaProgressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _mediaProgressTimer.Tick += (_, _) => _viewModel.Media.RefreshProgress(DateTimeOffset.UtcNow);

        _focusVisualTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _focusVisualTimer.Tick += (_, _) => _viewModel.Timer.RefreshVisualTick();

        _viewModel.StateMachine.StateChanged += OnNotchStateChanged;
        _viewModel.PropertyChanged += OnNotchViewModelPropertyChanged;
        _viewModel.Media.PropertyChanged += OnMediaPropertyChanged;
        _viewModel.Timer.PropertyChanged += OnTimerPropertyChanged;
        _settingsService.SettingsChanged += OnAppSettingsChanged;
        ClipboardPanel.CloseRequested += (_, _) => _viewModel.StateMachine.RequestCollapse();
        ClipboardPanel.SearchFocusRequested += (_, _) => OverlayWindowHelper.ActivateForKeyboard(this);
        NotesPanel.EditorFocusRequested += (_, _) => OverlayWindowHelper.ActivateForKeyboard(this);
        TimerPanel.InputFocusRequested += (_, _) => OverlayWindowHelper.ActivateForKeyboard(this);
        ExpandedClockContent.OpenMediaRequested += (_, _) => ActivateTab(NotchTab.Media);
        ExpandedClockContent.OpenTimerRequested += (_, _) => ActivateTab(NotchTab.Timer);
        _viewModel.Notes.CopyHandler = text => _clipboardService.TrySetText(text);
        _windowService.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _windowService.SystemSuspended += OnSystemSuspended;
        _windowService.SystemResumed += OnSystemResumed;
        _windowService.SessionLocked += OnSessionLocked;
        _windowService.SessionUnlocked += OnSessionUnlocked;
        IsVisibleChanged += OnWindowIsVisibleChanged;

        _trayIconService.ToggleVisibilityRequested += (_, _) => Dispatcher.Invoke(ToggleVisibility);
        _trayIconService.TogglePinRequested += (_, _) => Dispatcher.Invoke(() => _viewModel.StateMachine.TogglePin());
        _trayIconService.ToggleHoverRequested += (_, _) => Dispatcher.Invoke(() => _ = ToggleHoverAsync());
        _trayIconService.SettingsRequested += (_, _) => Dispatcher.Invoke(() => _settingsWindowService.Show(SettingsSectionId.General));
        _trayIconService.AboutRequested += (_, _) => Dispatcher.Invoke(() => _settingsWindowService.Show(SettingsSectionId.About));
        _trayIconService.ExitRequested += (_, _) => Dispatcher.Invoke(ExitApplication);

        if (_shortcutService is not null)
        {
            _shortcutService.ShortcutPressed += (_, action) => Dispatcher.Invoke(() => HandleShortcutAction(action));
        }
        else
        {
            _hotkeyService.HotkeyPressed += (_, _) => Dispatcher.Invoke(HandleGlobalHotkey);
        }

        if (_fullscreenService is not null)
        {
            _fullscreenService.FullscreenChanged += OnFullscreenChanged;
        }

        UpdateNotchGeometry(_currentWidth, _currentHeight, _currentRadius);
    }

    internal bool IsExiting => _isExiting;

    private async void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        await EnsureInitializedAsync();
    }

    /// <summary>
    /// Idempotent startup initialization safe to invoke both from <c>Loaded</c> and directly
    /// during zero-flash hidden startup (after <c>EnsureHandle</c>, without calling <c>Show</c>).
    /// </summary>
    public Task EnsureInitializedAsync()
    {
        if (_initializationTask is { IsFaulted: true } or { IsCanceled: true } && !_isExiting)
        {
            _initializationTask = null;
        }

        return _initializationTask ??= InitializeCoreAsync();
    }

    private async Task InitializeCoreAsync()
    {
        if (_isExiting)
        {
            return;
        }

        _lifetimeCts ??= new CancellationTokenSource();
        var ct = _lifetimeCts.Token;
        if (ct.IsCancellationRequested)
        {
            return;
        }

        try
        {
            await InitializeServicesAndViewsAsync(ct);
        }
        catch (OperationCanceledException) when (_isExiting || ct.IsCancellationRequested)
        {
            // Expected lifetime cancellation from accepted application shutdown completes cleanly.
        }
        catch
        {
            if (!_isExiting)
            {
                _initializationTask = null;
            }

            throw;
        }
    }

    private async Task InitializeServicesAndViewsAsync(CancellationToken ct)
    {

        await _viewModel.LoadSettingsAsync(ct);
        if (_isExiting || ct.IsCancellationRequested)
        {
            return;
        }

        if (!_windowServicesAttached)
        {
            _windowServicesAttached = true;
            _themeService.StartListening();
            _themeService.EffectiveThemeChanged += OnEffectiveThemeChanged;
            _themeService.Apply(_viewModel.CurrentSettings);
            _viewModel.Media.SetHighContrast(_themeService.IsHighContrastActive);
            _viewModel.Media.SetNotchBackgroundHex(_viewModel.CurrentSettings.Appearance.NotchBackgroundHex);
            ApplyCurrentNotchGeometry();
            RebuildWidgetNavigation(_viewModel.CurrentSettings.Widgets);
            _hoverIntentTimer.Interval = TimeSpan.FromMilliseconds(_viewModel.HoverDelayMs);
            _mouseLeaveTimer.Interval = TimeSpan.FromMilliseconds(_viewModel.CollapseDelayMs);

            OverlayWindowHelper.ApplyOverlayStyles(this, noActivate: true);
            RepositionOnSelectedMonitor();

            _displayPowerMonitor.Attach(this);
            _displayPowerMonitor.DisplayStateChanged += OnDisplayPowerChanged;

            var mainHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (mainHwnd != IntPtr.Zero)
            {
                _taskbarCreatedMessage = WindowsPlatformWindowService.RegisterTaskbarCreatedMessage();
                _mainHwndSource = System.Windows.Interop.HwndSource.FromHwnd(mainHwnd);
                _mainHwndSource?.AddHook(OnMainWindowMessage);
            }

            if (_clipboardService is WindowsClipboardService winClipboard)
            {
                winClipboard.Attach(this);
            }

            if (_shortcutService is WindowsHotkeyService winHotkeys)
            {
                winHotkeys.AttachWindow(this);
                _ = winHotkeys.ApplyAll(_viewModel.CurrentSettings.Shortcuts);
                SyncShortcutHint();
            }
            else if (_shortcutService is not null)
            {
                _ = _shortcutService.ApplyAll(_viewModel.CurrentSettings.Shortcuts);
                SyncShortcutHint();
            }
            else
            {
                var registered = _hotkeyService.Register(this);
                _viewModel.ShortcutHintText = registered ? _hotkeyService.DisplayGesture : "Shortcut unavailable";
            }

            var trayAvailable = _trayIconService.Initialize(
                isVisible: IsVisible,
                isPinned: _viewModel.StateMachine.IsPinned,
                hoverToExpand: _viewModel.HoverToExpand);

            // Apply StartHiddenInTray only after confirming the real tray recovery path is available.
            _visibilityPolicy.InitializeStartup(
                _viewModel.CurrentSettings.Behavior.StartHiddenInTray,
                trayAvailable: trayAvailable);
            ApplyEffectiveVisibility();

            if (_fullscreenService is not null && _viewModel.CurrentSettings.Behavior.HideInFullscreen)
            {
                var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                _fullscreenMonitoringEnabled = _fullscreenService.Start(_lastMonitorDeviceName, hwnd);
            }

            SyncMenuLabels();
            ScheduleNextMinuteTick();
            SyncMediaPresentation();
        }
        await _viewModel.Notes.InitializeAsync(ct);
        if (_isExiting || ct.IsCancellationRequested)
        {
            return;
        }

        await _viewModel.Timer.InitializeAsync(ct);
        if (_isExiting || ct.IsCancellationRequested)
        {
            return;
        }

        await _viewModel.Media.InitializeAsync(ct);
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_isExiting)
        {
            // Keep Moxi resident in the system tray unless explicitly exited.
            e.Cancel = true;
            Hide();
            _trayIconService.UpdateState(false, _viewModel.StateMachine.IsPinned, _viewModel.HoverToExpand);
            return;
        }

        StopRenderingLoop();
        StopPlaybackBars();
        _hoverIntentTimer.Stop();
        _mouseLeaveTimer.Stop();
        _dragLeaveTimer.Stop();
        _clockTimer.Stop();
        _mediaProgressTimer.Stop();
        _focusVisualTimer.Stop();
        SettleMotionImmediately();
        StopPlaybackBars();

        _viewModel.StateMachine.StateChanged -= OnNotchStateChanged;
        _viewModel.PropertyChanged -= OnNotchViewModelPropertyChanged;
        _viewModel.Media.PropertyChanged -= OnMediaPropertyChanged;
        _viewModel.Timer.PropertyChanged -= OnTimerPropertyChanged;
        _settingsService.SettingsChanged -= OnAppSettingsChanged;
        _windowService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _windowService.SystemSuspended -= OnSystemSuspended;
        _windowService.SystemResumed -= OnSystemResumed;
        _windowService.SessionLocked -= OnSessionLocked;
        _windowService.SessionUnlocked -= OnSessionUnlocked;
        IsVisibleChanged -= OnWindowIsVisibleChanged;

        if (_mainHwndSource is not null)
        {
            _mainHwndSource.RemoveHook(OnMainWindowMessage);
            _mainHwndSource = null;
        }

        _displayPowerMonitor.DisplayStateChanged -= OnDisplayPowerChanged;
        _displayPowerMonitor.Dispose();
        if (_fullscreenService is not null)
        {
            _fullscreenService.FullscreenChanged -= OnFullscreenChanged;
            _fullscreenService.Dispose();
        }

        _shortcutService?.Dispose();
        _settingsWindowService.Dispose();
        _themeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        _themeService.Dispose();
        _viewModel.Monitor.Dispose();
        _viewModel.Timer.Dispose();
        _viewModel.Notes.Dispose();
        _viewModel.Clipboard.Dispose();
        _clipboardService.Dispose();
        _viewModel.Shelf.Dispose();
        _viewModel.Media.Dispose();
        CancelSessionSwitcherRefresh();

        _hotkeyService.Dispose();
        _trayIconService.Dispose();
        var lifetimeCts = _lifetimeCts;
        _lifetimeCts = null;
        if (lifetimeCts is not null)
        {
            lifetimeCts.Cancel();
            var initTask = _initializationTask;
            if (initTask is null || initTask.IsCompleted)
            {
                lifetimeCts.Dispose();
            }
            else
            {
                _ = initTask.ContinueWith(
                    static (_, state) => ((CancellationTokenSource)state!).Dispose(),
                    lifetimeCts,
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
    }

    private void OnNotchMouseEnter(object sender, MouseEventArgs e)
    {
        _isPointerInside = true;
        _mouseLeaveTimer.Stop();

        if (!_viewModel.HoverToExpand || _viewModel.StateMachine.IsExpandedOrExpanding)
        {
            return;
        }

        _hoverIntentTimer.Stop();
        _hoverIntentTimer.Start();
    }

    private void OnNotchMouseLeave(object sender, MouseEventArgs e)
    {
        _isPointerInside = false;
        _hoverIntentTimer.Stop();

        if (_viewModel.StateMachine.IsPinned)
        {
            return;
        }

        _mouseLeaveTimer.Stop();
        _mouseLeaveTimer.Start();
    }

    private void OnNotchLeftClick(object sender, MouseButtonEventArgs e)
    {
        _hoverIntentTimer.Stop();
        _mouseLeaveTimer.Stop();

        // If hover-intent just started expanding the notch moments ago, keep it expanded instead of immediately closing.
        if (_viewModel.StateMachine.CurrentState == NotchState.Expanding
            && (DateTime.UtcNow - _lastHoverExpandUtc).TotalMilliseconds < 400)
        {
            return;
        }

        _viewModel.StateMachine.ToggleExpand();
    }

    private void OnNotchRightClick(object sender, MouseButtonEventArgs e)
    {
        _hoverIntentTimer.Stop();
        _mouseLeaveTimer.Stop();
        SyncMenuLabels();
        NotchContextMenu.IsOpen = true;
        e.Handled = true;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_dragSession.IsActive)
            {
                ClearFileDragState(restoreTab: true);
                e.Handled = true;
                return;
            }

            _viewModel.StateMachine.HandleEscape();
            OverlayWindowHelper.ApplyOverlayStyles(this, noActivate: true);
            e.Handled = true;
        }
    }

    private void OnHoverIntentTick(object? sender, EventArgs e)
    {
        _hoverIntentTimer.Stop();
        if (_isPointerInside && _viewModel.HoverToExpand)
        {
            _lastHoverExpandUtc = DateTime.UtcNow;
            _viewModel.StateMachine.RequestExpand();
        }
    }

    private void OnMouseLeaveTick(object? sender, EventArgs e)
    {
        _mouseLeaveTimer.Stop();
        if (!_isPointerInside
            && !IsKeyboardFocusWithin
            && !NotchContextMenu.IsOpen
            && !SessionMenu.IsOpen
            && !MoreWidgetsMenu.IsOpen
            && !MediaPlayer.IsSeeking
            && !ClipboardPanel.IsInteracting
            && !_viewModel.Clipboard.IsConfirmingClear
            && !_viewModel.Clipboard.IsConfirmingDisable
            && !ShelfPanel.IsDraggingOut
            && !_dragSession.IsActive
            && !_viewModel.Shelf.IsConfirmingClear
            && !NotesPanel.IsEditingNote
            && !_viewModel.Notes.IsConfirmingDelete
            && !_viewModel.Timer.IsConfirmingResetStats
            && !_viewModel.Timer.IsCustomDialogOpen
            && !_viewModel.StateMachine.IsPinned)
        {
            _viewModel.StateMachine.RequestCollapse();
        }
    }

    private void OnFileDragEnter(object sender, DragEventArgs e)
    {
        if (!IsEligibleFileDrop(e))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        _dragLeaveTimer.Stop();
        _mouseLeaveTimer.Stop();
        _hoverIntentTimer.Stop();

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        var existing = _viewModel.Shelf.GetNormalizedPathSet();
        var (canAccept, message) = FileDragPolicy.ClassifyDropPreview(
            paths,
            _viewModel.Shelf.Count,
            _viewModel.Shelf.MaxItems,
            existing);

        if (_dragSession.Begin(_viewModel.ActiveTab, _viewModel.StateMachine.IsExpandedOrExpanding))
        {
            _viewModel.ActiveTab = NotchTab.Shelf;
            _viewModel.Shelf.DropTargetText = message;
            _viewModel.Shelf.IsDropTargetRejected = !canAccept;
            _viewModel.Shelf.IsDropTargetActive = true;
            if (_dragSession.ExpandedByDrag)
            {
                _viewModel.StateMachine.RequestExpand();
            }
        }
        else
        {
            _viewModel.Shelf.DropTargetText = message;
            _viewModel.Shelf.IsDropTargetRejected = !canAccept;
            _viewModel.Shelf.IsDropTargetActive = true;
        }

        e.Effects = canAccept ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnFileDragOver(object sender, DragEventArgs e)
    {
        if (!IsEligibleFileDrop(e))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        _dragLeaveTimer.Stop();
        e.Effects = _viewModel.Shelf.IsDropTargetRejected ? DragDropEffects.None : DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnFileDragLeave(object sender, DragEventArgs e)
    {
        if (_dragSession.IsActive)
        {
            _dragLeaveTimer.Stop();
            _dragLeaveTimer.Start();
        }
    }

    private void OnDragLeaveTick(object? sender, EventArgs e)
    {
        _dragLeaveTimer.Stop();
        if (_dragSession.IsActive)
        {
            ClearFileDragState(restoreTab: true);
        }
    }

    private async void OnFileDrop(object sender, DragEventArgs e)
    {
        _dragLeaveTimer.Stop();
        if (!IsEligibleFileDrop(e))
        {
            ClearFileDragState(restoreTab: true);
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (paths is null || paths.Length == 0)
        {
            ClearFileDragState(restoreTab: true);
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var existing = _viewModel.Shelf.GetNormalizedPathSet();
        var mayAccept = FileDragPolicy.HasPotentiallyEligiblePath(
            paths,
            _viewModel.Shelf.Count,
            _viewModel.Shelf.MaxItems,
            existing);

        if (!mayAccept)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            ClearFileDragState(restoreTab: true);
            _viewModel.Shelf.SetRejectedDropFeedback(paths, _viewModel.Shelf.Count, _viewModel.Shelf.MaxItems, existing);
            return;
        }

        // Set DragDropEffects synchronously before awaiting async metadata inspection.
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;

        _dragSession.CompleteDrop();
        _viewModel.Shelf.IsDropTargetActive = false;
        _viewModel.Shelf.IsDropTargetRejected = false;
        _viewModel.ActiveTab = NotchTab.Shelf;

        await _viewModel.Shelf.AddPathsAsync(paths);
    }

    private bool IsEligibleFileDrop(DragEventArgs e) =>
        NotchNavigationCoordinator.CanAcceptFileDrop(_viewModel.CurrentSettings.Widgets)
        && FileDragPolicy.IsEligibleDrop(
            isSelfDrag: ShelfPanel.IsDraggingOut,
            hasFileDropData: e.Data.GetDataPresent(DataFormats.FileDrop),
            allowsCopy: e.AllowedEffects.HasFlag(DragDropEffects.Copy));

    private void ClearFileDragState(bool restoreTab)
    {
        _dragLeaveTimer.Stop();
        _viewModel.Shelf.IsDropTargetActive = false;
        _viewModel.Shelf.IsDropTargetRejected = false;

        if (!restoreTab)
        {
            _dragSession.CompleteDrop();
            return;
        }

        var (shouldRestoreTab, previousTab, shouldCollapse) = _dragSession.Cancel(_viewModel.StateMachine.IsPinned);
        if (shouldRestoreTab)
        {
            var prevId = NotchNavigationCatalog.Get(previousTab).WidgetId;
            var safeId = NotchNavigationCoordinator.RevalidateRestoredWidget(_viewModel.CurrentSettings.Widgets, prevId);
            _viewModel.ActiveTab = NotchNavigationCatalog.FindByWidgetId(safeId)?.Tab ?? NotchTab.Home;
        }

        if (shouldCollapse)
        {
            _viewModel.StateMachine.RequestCollapse();
        }
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        _viewModel.UpdateClock(DateTime.Now);
        ScheduleNextMinuteTick();
    }

    private void ScheduleNextMinuteTick()
    {
        var now = DateTime.Now;
        var nextMinute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0).AddMinutes(1);
        var delay = nextMinute - now;
        if (delay < TimeSpan.FromMilliseconds(250))
        {
            delay = TimeSpan.FromSeconds(1);
        }

        _clockTimer.Interval = delay;
        _clockTimer.Start();
    }

    private void OnNotchStateChanged(object? sender, NotchState state)
    {
        SyncMenuLabels();
        _trayIconService.UpdateState(IsVisible, _viewModel.StateMachine.IsPinned, _viewModel.HoverToExpand);

        if (state == NotchState.Expanding)
        {
            var resolvedId = _navCoordinator.EnsureExpandedSession(_viewModel.CurrentSettings.Widgets, _viewModel.Media.HasActiveMedia);
            if (resolvedId is not null && !_dragSession.IsActive)
            {
                var resolvedItem = NotchNavigationCatalog.FindByWidgetId(resolvedId);
                if (resolvedItem is not null)
                {
                    _viewModel.ActiveTab = resolvedItem.Tab;
                }
            }

            AnimateSurface(ExpandedWidth, GetTargetExpandedHeight(), _viewModel.ExpandedCornerRadius, expanding: true);
        }
        else if (state == NotchState.Collapsing)
        {
            _ = _viewModel.Notes.FlushPendingSaveAsync();
            AnimateSurface(_collapsedTargetWidth, _viewModel.CollapsedHeight, _viewModel.CollapsedCornerRadius, expanding: false);
        }
        else if (state == NotchState.Pinned)
        {
            var resolvedId = _navCoordinator.EnsureExpandedSession(_viewModel.CurrentSettings.Widgets, _viewModel.Media.HasActiveMedia);
            if (resolvedId is not null && !_dragSession.IsActive)
            {
                var resolvedItem = NotchNavigationCatalog.FindByWidgetId(resolvedId);
                if (resolvedItem is not null)
                {
                    _viewModel.ActiveTab = resolvedItem.Tab;
                }
            }

            PinButton.Style = (Style)FindResource("MoxiPinActiveButtonStyle");
            PinButton.ToolTip = "Unpin notch";
            ExpandedClockContent.SetStateCaption("Pinned open");
            var targetHeight = GetTargetExpandedHeight();
            if (_currentWidth < ExpandedWidth - 1 || Math.Abs(_currentHeight - targetHeight) > 1 || _motion.IsAnimating)
            {
                AnimateSurface(ExpandedWidth, targetHeight, _viewModel.ExpandedCornerRadius, expanding: true);
            }
        }
        else if (state == NotchState.Expanded)
        {
            PinButton.Style = (Style)FindResource("MoxiIconButtonStyle");
            PinButton.ToolTip = "Pin notch open";
            ExpandedClockContent.SetStateCaption("Click or Esc to collapse");
        }
        else if (state == NotchState.Collapsed)
        {
            _navCoordinator.EndExpandedSession();
            PinButton.Style = (Style)FindResource("MoxiIconButtonStyle");
            OverlayWindowHelper.ApplyOverlayStyles(this, noActivate: true);
        }

        UpdateMediaProgressTimer();
        UpdateFocusVisualTimer();
        UpdatePlaybackBarsAnimation();
        UpdateMonitorSampling();
    }

    private void OnNotchViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotchViewModel.HoverDelayMs))
        {
            _hoverIntentTimer.Interval = TimeSpan.FromMilliseconds(_viewModel.HoverDelayMs);
        }
        else if (e.PropertyName == nameof(NotchViewModel.CollapseDelayMs))
        {
            _mouseLeaveTimer.Interval = TimeSpan.FromMilliseconds(_viewModel.CollapseDelayMs);
        }
        else if (e.PropertyName is nameof(NotchViewModel.ReduceMotion)
            or nameof(NotchViewModel.MotionMode)
            or nameof(NotchViewModel.EffectiveMotionMode))
        {
            MotionBehavior.SetEffectiveMode(this, _viewModel.EffectiveMotionMode);
            if (_viewModel.ReduceMotion)
            {
                SettleMotionImmediately();
            }

            UpdatePlaybackBarsAnimation();
        }
        else if (e.PropertyName is nameof(NotchViewModel.CollapsedWidth)
            or nameof(NotchViewModel.CollapsedHeight)
            or nameof(NotchViewModel.CollapsedCornerRadius)
            or nameof(NotchViewModel.ExpandedCornerRadius)
            or nameof(NotchViewModel.ShowCollapsedMediaTitle))
        {
            SyncMediaPresentation();
            ApplyCurrentNotchGeometry();
        }
        else if (e.PropertyName == nameof(NotchViewModel.ActiveTab))
        {
            var previousTab = _lastAnimatedTab;
            _lastAnimatedTab = _viewModel.ActiveTab;
            SyncMediaPresentation();
            if (_viewModel.StateMachine.IsExpandedOrExpanding)
            {
                AnimateWidgetSwitch(previousTab, _viewModel.ActiveTab);
                AnimateSurface(ExpandedWidth, GetTargetExpandedHeight(), _viewModel.ExpandedCornerRadius, expanding: true, isTabResizeOnly: true);
            }
        }
    }

    private void OnAppSettingsChanged(object? sender, MoxiSettings settings)
    {
        if (_isExiting || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        void ApplyOnDispatcher()
        {
            if (_isExiting || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            var latest = _settingsService.IsLoaded ? _settingsService.Current : settings;
            _themeService.Apply(latest);
            _viewModel.Media.SetHighContrast(_themeService.IsHighContrastActive);
            _viewModel.Media.SetNotchBackgroundHex(latest.Appearance.NotchBackgroundHex);
            _viewModel.Timer.RefreshThemeBrushes();

            var primaryItems = NotchNavigationCatalog.GetGroup(latest.Widgets, WidgetPlacement.Primary);
            var signature = string.Join("|", primaryItems.Select(i => i.WidgetId));
            if (!string.Equals(signature, _lastPrimaryLayoutSignature, StringComparison.Ordinal))
            {
                RebuildWidgetNavigation(latest.Widgets);
            }

            _moreMenuDirty = true;

            if (!NotchNavigationCoordinator.CanAcceptFileDrop(latest.Widgets) && _dragSession.IsActive)
            {
                ClearFileDragState(restoreTab: true);
            }

            var activeId = NotchNavigationCatalog.Get(_viewModel.ActiveTab).WidgetId;
            var fallbackId = WidgetNavigationPolicy.ResolveFallbackWhenHidden(latest.Widgets, activeId);
            if (!string.Equals(fallbackId, activeId, StringComparison.OrdinalIgnoreCase))
            {
                if (_viewModel.ActiveTab == NotchTab.Notes)
                {
                    var rev = ++_hideFallbackRevision;
                    _ = HandleHiddenNotesFallbackAsync(rev);
                }
                else
                {
                    ActivateTab(NotchTab.Home, isManualSelection: false);
                }
            }

            SyncShortcutHint();
            var posSignature = $"{latest.MonitorMode}|{latest.PreferredMonitorDeviceName}|{latest.Behavior.HorizontalPosition}|{latest.Behavior.HorizontalOffsetDip}";
            if (!string.Equals(posSignature, _lastPositionSignature, StringComparison.Ordinal))
            {
                _lastPositionSignature = posSignature;
                RepositionOnSelectedMonitor();
            }

            if (_fullscreenService is not null && latest.Behavior.HideInFullscreen != _fullscreenMonitoringEnabled)
            {
                if (latest.Behavior.HideInFullscreen)
                {
                    var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
                    _fullscreenMonitoringEnabled = _fullscreenService.Start(_lastMonitorDeviceName, hwnd);
                }
                else
                {
                    _fullscreenService.StopMonitoring();
                    _fullscreenMonitoringEnabled = false;
                    _visibilityPolicy.SetFullscreenSuppressed(false);
                    ApplyEffectiveVisibility();
                }
            }

            SyncMediaPresentation();
        }

        if (Dispatcher.CheckAccess())
        {
            ApplyOnDispatcher();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(ApplyOnDispatcher);
        }
    }

    private async Task HandleHiddenNotesFallbackAsync(long revision)
    {
        var saved = await _viewModel.Notes.FlushPendingSaveAsync();
        if (!saved || _viewModel.Notes.HasUnsavedChanges)
        {
            return;
        }

        await Dispatcher.InvokeAsync(() =>
        {
            if (_isExiting || revision != _hideFallbackRevision || _viewModel.ActiveTab != NotchTab.Notes)
            {
                return;
            }

            // Re-check placement and draft state in case Quick Notes was restored or edited while saving.
            if (_viewModel.Notes.HasUnsavedChanges)
            {
                return;
            }

            var placement = WidgetLayoutValidator.GetPlacement(_viewModel.CurrentSettings.Widgets, WidgetLayoutSettings.NotesWidgetId);
            if (placement == WidgetPlacement.Hidden)
            {
                ActivateTab(NotchTab.Home, isManualSelection: false);
            }
        });
    }

    private bool IsUserInteractingOrFocused() =>
        _dragSession.IsActive
        || MoreWidgetsMenu.IsOpen
        || SessionMenu.IsOpen
        || NotchContextMenu.IsOpen
        || Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase;

    private void RebuildWidgetNavigation(WidgetLayoutSettings layout)
    {
        var primaryItems = NotchNavigationCatalog.GetGroup(layout, WidgetPlacement.Primary);
        _lastPrimaryLayoutSignature = string.Join("|", primaryItems.Select(i => i.WidgetId));
        _moreMenuDirty = true;

        PrimaryNavPanel.Children.Clear();
        _primaryButtons.Clear();

        foreach (var item in primaryItems)
        {
            var iconPath = new System.Windows.Shapes.Path
            {
                Width = 12,
                Height = 12,
                Stretch = Stretch.Uniform,
                Data = NotchNavigationCatalog.GetFrozenIconGeometry(item.WidgetId),
            };

            var button = new Button
            {
                Style = (Style)FindResource("MoxiIconButtonStyle"),
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 0, 2, 0),
                ToolTip = item.DisplayName,
                Content = iconPath,
            };
            iconPath.SetBinding(System.Windows.Shapes.Shape.FillProperty, new System.Windows.Data.Binding(nameof(Button.Foreground))
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(Button), 1),
            });
            System.Windows.Automation.AutomationProperties.SetName(button, item.AccessibleName);
            var tab = item.Tab;
            button.Click += (_, e) =>
            {
                e.Handled = true;
                ActivateTab(tab, isManualSelection: true);
            };

            _primaryButtons[item.Tab] = button;
            PrimaryNavPanel.Children.Add(button);
        }
    }

    private void ApplyCurrentNotchGeometry()
    {
        if (_animating)
        {
            var state = _viewModel.StateMachine.CurrentState;
            var expanded = _viewModel.StateMachine.IsExpandedOrExpanding;
            var isResizeOnly = state is NotchState.Collapsed or NotchState.Expanded or NotchState.Pinned;
            AnimateSurface(
                expanded ? ExpandedWidth : _collapsedTargetWidth,
                expanded ? GetTargetExpandedHeight() : _viewModel.CollapsedHeight,
                expanded ? _viewModel.ExpandedCornerRadius : _viewModel.CollapsedCornerRadius,
                expanded,
                isTabResizeOnly: isResizeOnly);
            return;
        }

        if (_viewModel.StateMachine.IsExpandedOrExpanding)
        {
            _currentWidth = ExpandedWidth;
            _currentHeight = GetTargetExpandedHeight();
            _currentRadius = _viewModel.ExpandedCornerRadius;
            _motion.SettleImmediately(_currentWidth, _currentHeight, _currentRadius, expanded: true);
        }
        else
        {
            _currentWidth = _collapsedTargetWidth;
            _currentHeight = _viewModel.CollapsedHeight;
            _currentRadius = _viewModel.CollapsedCornerRadius;
            CollapsedLayer.Width = _currentWidth;
            CollapsedLayer.Height = _currentHeight;
            _motion.SettleImmediately(_currentWidth, _currentHeight, _currentRadius, expanded: false);
        }

        UpdateNotchGeometry(_currentWidth, _currentHeight, _currentRadius);
    }

    private void OnMediaPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MediaViewModel.HasActiveMedia)
            or nameof(MediaViewModel.IsPlaying)
            or nameof(MediaViewModel.IsPaused)
            or nameof(MediaViewModel.Title)
            or nameof(MediaViewModel.SourceName)
            or nameof(MediaViewModel.AccentBrush)
            or nameof(MediaViewModel.HasMultipleSessions)
            or nameof(MediaViewModel.AvailableSessions))
        {
            if (e.PropertyName == nameof(MediaViewModel.AvailableSessions))
            {
                if (SessionMenu.IsOpen)
                {
                    PopulateSessionMenuItems();
                }

                return;
            }
            if (e.PropertyName == nameof(MediaViewModel.HasActiveMedia))
            {
                var layout = _viewModel.CurrentSettings.Widgets;
                var activeId = NotchNavigationCatalog.Get(_viewModel.ActiveTab).WidgetId;
                if (_navCoordinator.ShouldAutoSwitchToMedia(
                        layout,
                        _viewModel.Media.HasActiveMedia,
                        activeId,
                        isDraggingOrFocused: IsUserInteractingOrFocused()))
                {
                    _viewModel.ActiveTab = NotchTab.Media;
                }
                else if (!_viewModel.Media.HasActiveMedia
                    && _viewModel.ActiveTab == NotchTab.Media
                    && !_navCoordinator.UserManuallySelectedInSession
                    && !IsUserInteractingOrFocused())
                {
                    _viewModel.ActiveTab = NotchTab.Home;
                }
            }

            SyncMediaPresentation();
        }
    }

    private void OnTimerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TimerViewModel.IsRunning)
            or nameof(TimerViewModel.IsActiveForCollapsed))
        {
            UpdateFocusVisualTimer();
            SyncMediaPresentation();
        }
    }

    private void UpdateMonitorSampling()
    {
        var activeItem = NotchNavigationCatalog.Get(_viewModel.ActiveTab);
        var shouldSample = Moxi.Core.Monitoring.SystemMonitorOptions.ShouldSample(
            _viewModel.ActiveTab == NotchTab.Monitor
                && WidgetLayoutValidator.GetPlacement(_viewModel.CurrentSettings.Widgets, WidgetLayoutSettings.MonitorWidgetId) != WidgetPlacement.Hidden,
            _viewModel.StateMachine.IsExpandedOrExpanding,
            IsVisible,
            _displayPowerMonitor.IsDisplayOn,
            _isSystemSuspended || _isSessionLocked);
        _ = activeItem;

        _viewModel.Monitor.SetActive(shouldSample);
    }

    private void UpdateFocusVisualTimer()
    {
        var shouldTick = IsVisible
            && !_isSystemSuspended
            && !_isSessionLocked
            && _displayPowerMonitor.IsDisplayOn
            && _viewModel.Timer.IsRunning;

        if (shouldTick)
        {
            _viewModel.Timer.RefreshVisualTick();
            if (!_focusVisualTimer.IsEnabled)
            {
                _focusVisualTimer.Start();
            }
        }
        else if (_focusVisualTimer.IsEnabled)
        {
            _focusVisualTimer.Stop();
        }
    }

    private double GetTargetExpandedHeight() =>
        NotchNavigationCatalog.UsesTallHeight(_viewModel.ActiveTab)
            ? ClipboardExpandedHeight
            : ExpandedHeight;

    private void ActivateTab(NotchTab tab, bool isManualSelection = true)
    {
        if (isManualSelection)
        {
            _hideFallbackRevision++;
            _navCoordinator.RecordManualSelection();
        }

        if (tab != NotchTab.Notes)
        {
            _ = _viewModel.Notes.FlushPendingSaveAsync();
        }

        if (tab == NotchTab.Calendar)
        {
            _viewModel.Calendar.SyncToday();
        }

        _viewModel.ActiveTab = tab;

        if (tab == NotchTab.Shelf)
        {
            _ = _viewModel.Shelf.RefreshStatusesAsync();
        }
    }

    private void OnNavHomeClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Home);
    }

    private void OnNavMediaClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Media);
    }

    private void OnNavClipboardClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Clipboard);
    }

    private void OnNavShelfClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Shelf);
    }

    private void OnNavNotesClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Notes);
    }

    private void OnNavTimerClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Timer);
    }

    private void OnNavCalendarClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Calendar);
    }

    private void OnNavMonitorClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ActivateTab(NotchTab.Monitor);
    }

    private void OnNavMoreClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var active = _viewModel.ActiveTab;
        if (_moreMenuDirty || MoreWidgetsMenu.Items.Count == 0)
        {
            var overflowItems = NotchNavigationCatalog.GetOverflowItems(layout: _viewModel.CurrentSettings.Widgets);
            MoreWidgetsMenu.Items.Clear();

            foreach (var item in overflowItems)
            {
                var iconPath = new System.Windows.Shapes.Path
                {
                    Width = 13,
                    Height = 13,
                    Stretch = Stretch.Uniform,
                    Data = NotchNavigationCatalog.GetFrozenIconGeometry(item.WidgetId),
                };
                iconPath.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "MoxiSecondaryTextBrush");

                var menuItem = new MenuItem
                {
                    Header = active == item.Tab ? $"●  {item.DisplayName}" : item.DisplayName,
                    Icon = iconPath,
                    Tag = item,
                    Style = (Style)FindResource("MoxiMenuItemStyle"),
                };
                System.Windows.Automation.AutomationProperties.SetName(menuItem, item.AccessibleName);
                var tab = item.Tab;
                menuItem.Click += (_, args) =>
                {
                    args.Handled = true;
                    ActivateTab(tab);
                };
                MoreWidgetsMenu.Items.Add(menuItem);
            }

            if (overflowItems.Count > 0)
            {
                var separator = new Separator();
                separator.SetResourceReference(Control.BackgroundProperty, "MoxiSubtleBorderBrush");
                MoreWidgetsMenu.Items.Add(separator);
            }

            var settingsIcon = new System.Windows.Shapes.Path
            {
                Width = 13,
                Height = 13,
                Stretch = Stretch.Uniform,
                Data = Geometry.Parse(NotchNavigationCatalog.SettingsIconData),
            };
            settingsIcon.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "MoxiSecondaryTextBrush");

            var settingsItem = new MenuItem
            {
                Header = "Settings…",
                Icon = settingsIcon,
                Style = (Style)FindResource("MoxiMenuItemStyle"),
            };
            settingsItem.Click += OnMenuSettingsClick;
            MoreWidgetsMenu.Items.Add(settingsItem);
            _moreMenuDirty = false;
        }
        else
        {
            foreach (var obj in MoreWidgetsMenu.Items)
            {
                if (obj is MenuItem { Tag: NotchNavigationItem item } menuItem)
                {
                    var expected = active == item.Tab ? $"●  {item.DisplayName}" : item.DisplayName;
                    if (!string.Equals(menuItem.Header as string, expected, StringComparison.Ordinal))
                    {
                        menuItem.Header = expected;
                    }
                }
            }
        }

        MoreWidgetsMenu.PlacementTarget = NavMoreButton;
        MoreWidgetsMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        MoreWidgetsMenu.IsOpen = true;
    }

    private void OnMoreWidgetsMenuClosed(object? sender, RoutedEventArgs e)
    {
        if (IsKeyboardFocusWithin || NavMoreButton.IsKeyboardFocused)
        {
            NavMoreButton.Focus();
        }
    }

    private void SyncMediaPresentation()
    {
        var hasMedia = _viewModel.Media.HasActiveMedia;
        var hasTimer = _viewModel.Timer.IsActiveForCollapsed;
        var activeTab = _viewModel.ActiveTab;

        var maxCollapsedWidth = _availableCollapsedBodyWidth;
        var collapsedSpec = _viewModel.ResolveCollapsedPresentation(maxCollapsedWidth);
        var previousTargetWidth = _collapsedTargetWidth;
        _collapsedTargetWidth = collapsedSpec.TargetWidth;

        // Collapsed notch: adaptive idle clock, timer pill, media pill, or combined media+timer pill.
        CollapsedClockContent.Visibility = collapsedSpec.ShowClock && !hasMedia
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedTimerContent.Visibility = collapsedSpec.ShowTimer && !hasMedia
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedTimerStatusText.Visibility = !string.IsNullOrEmpty(collapsedSpec.TimerStatusLabel)
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (!string.Equals(CollapsedTimerStatusText.Text, collapsedSpec.TimerStatusLabel, StringComparison.Ordinal))
        {
            CollapsedTimerStatusText.Text = collapsedSpec.TimerStatusLabel;
        }

        CollapsedMediaContent.Visibility = hasMedia
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedMediaContent.Margin = collapsedSpec.IsNarrowConstrained
            ? new Thickness(8, 0, 8, 0)
            : new Thickness(14, 0, 14, 0);
        CollapsedMediaArtworkBorder.Visibility = collapsedSpec.ShowMediaArtwork
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedMediaTimerChip.Visibility = hasMedia && collapsedSpec.ShowTimer
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedMediaTitleText.Visibility = collapsedSpec.ShowMediaTitle
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedMediaPrivateClock.Visibility = hasMedia && !collapsedSpec.ShowMediaTitle && !collapsedSpec.ShowTimer
            ? Visibility.Visible
            : Visibility.Collapsed;
        PlaybackBars.Visibility = collapsedSpec.ShowPlaybackBars
            ? Visibility.Visible
            : Visibility.Collapsed;
        CollapsedMediaPausedGlyph.Visibility = collapsedSpec.ShowMediaPausedGlyph
            ? Visibility.Visible
            : Visibility.Collapsed;

        // Privacy guarantee: never bind raw Media.Title or expose hidden track titles via tooltip or automation.
        var safeCollapsedTitle = collapsedSpec.ShowMediaTitle ? collapsedSpec.SafeMediaTitle : string.Empty;
        if (!string.Equals(CollapsedMediaTitleText.Text, safeCollapsedTitle, StringComparison.Ordinal))
        {
            CollapsedMediaTitleText.Text = safeCollapsedTitle;
        }

        var desiredToolTip = collapsedSpec.ShowMediaTitle ? safeCollapsedTitle : null;
        if (!Equals(CollapsedMediaTitleText.ToolTip, desiredToolTip))
        {
            CollapsedMediaTitleText.ToolTip = desiredToolTip;
        }

        var desiredAutoName = collapsedSpec.ShowMediaTitle ? safeCollapsedTitle : "Active media";
        if (!string.Equals(System.Windows.Automation.AutomationProperties.GetName(CollapsedMediaTitleText), desiredAutoName, StringComparison.Ordinal))
        {
            System.Windows.Automation.AutomationProperties.SetName(CollapsedMediaTitleText, desiredAutoName);
        }

        if (CollapsedMediaTitleText.ReadLocalValue(System.Windows.Automation.AutomationProperties.HelpTextProperty) != DependencyProperty.UnsetValue)
        {
            CollapsedMediaTitleText.ClearValue(System.Windows.Automation.AutomationProperties.HelpTextProperty);
        }

        var currentState = _viewModel.StateMachine.CurrentState;
        if (!_viewModel.StateMachine.IsExpandedOrExpanding
            && Math.Abs(_collapsedTargetWidth - previousTargetWidth) > 0.5)
        {
            var isCollapsedResizeOnly = currentState == NotchState.Collapsed;
            AnimateSurface(_collapsedTargetWidth, _viewModel.CollapsedHeight, _viewModel.CollapsedCornerRadius, expanding: false, isTabResizeOnly: isCollapsedResizeOnly);
            if (!_isRepositioning && _availableCollapsedBodyWidth < (HostWidthDip - (ShoulderWidth * 2.0) - 0.5))
            {
                RepositionOnSelectedMonitor();
            }
        }
        else if (currentState == NotchState.Collapsed && !_animating)
        {
            CollapsedLayer.Width = _collapsedTargetWidth;
        }

        // Contextual Home presentation
        var homeSpec = _viewModel.ResolveHomePresentation();
        ExpandedClockContent.ApplyPresentation(homeSpec, _viewModel.Media.IsPlaying, _viewModel.Timer.IsRunning);

        // Expanded notch shows whichever tab the user (or auto-media fallback) selected,
        // including the dedicated Media empty state when Media is selected without an active session.
        ExpandedClockContent.Visibility = activeTab == NotchTab.Home ? Visibility.Visible : Visibility.Collapsed;
        MediaPlayer.Visibility = activeTab == NotchTab.Media ? Visibility.Visible : Visibility.Collapsed;

        ClipboardPanel.Visibility = activeTab == NotchTab.Clipboard ? Visibility.Visible : Visibility.Collapsed;
        ShelfPanel.Visibility = activeTab == NotchTab.Shelf ? Visibility.Visible : Visibility.Collapsed;
        NotesPanel.Visibility = activeTab == NotchTab.Notes ? Visibility.Visible : Visibility.Collapsed;
        TimerPanel.Visibility = activeTab == NotchTab.Timer ? Visibility.Visible : Visibility.Collapsed;
        CalendarPanel.Visibility = activeTab == NotchTab.Calendar ? Visibility.Visible : Visibility.Collapsed;
        MonitorPanel.Visibility = activeTab == NotchTab.Monitor ? Visibility.Visible : Visibility.Collapsed;
        ExpandedContentFrame.Height = GetTargetExpandedHeight();

        var layout = _viewModel.CurrentSettings.Widgets;
        var isSecondaryActive = NotchNavigationCatalog.IsOverflow(activeTab, layout);
        if (_lastNavStyledTab != activeTab
            || _lastNavStyledHasMedia != hasMedia
            || _lastNavStyledIsOverflow != isSecondaryActive
            || !string.Equals(_lastNavStyledLayoutSig, _lastPrimaryLayoutSignature, StringComparison.Ordinal))
        {
            _lastNavStyledTab = activeTab;
            _lastNavStyledHasMedia = hasMedia;
            _lastNavStyledIsOverflow = isSecondaryActive;
            _lastNavStyledLayoutSig = _lastPrimaryLayoutSignature;

            var activeStyle = (Style)FindResource("MoxiPinActiveButtonStyle");
            var normalStyle = (Style)FindResource("MoxiIconButtonStyle");
            foreach (var pair in _primaryButtons)
            {
                pair.Value.Style = activeTab == pair.Key ? activeStyle : normalStyle;
                if (pair.Key == NotchTab.Media)
                {
                    pair.Value.Visibility = hasMedia ? Visibility.Visible : Visibility.Collapsed;
                }
            }

            NavMoreButton.Style = isSecondaryActive ? activeStyle : normalStyle;
            NavMoreButton.Visibility = Visibility.Visible;
        }

        if (activeTab == NotchTab.Media)
        {
            var mediaDisplay = NotchNavigationCatalog.Get(NotchTab.Media).DisplayName;
            if (!string.Equals(HeaderTitleText.Text, mediaDisplay, StringComparison.Ordinal))
            {
                HeaderTitleText.Text = mediaDisplay;
            }

            var headerDotBrush = hasMedia
                ? _viewModel.Media.EffectiveAccentBrush
                : (Brush)FindResource("MoxiAccentBrush");
            if (!ReferenceEquals(HeaderAccentDot.Fill, headerDotBrush))
            {
                HeaderAccentDot.Fill = headerDotBrush;
            }

            var multiVis = hasMedia && _viewModel.Media.HasMultipleSessions
                ? Visibility.Visible
                : Visibility.Collapsed;
            if (SessionSwitcherButton.Visibility != multiVis)
            {
                SessionSwitcherButton.Visibility = multiVis;
            }
        }
        else if (activeTab == NotchTab.Timer)
        {
            HeaderTitleText.Text = NotchNavigationCatalog.Get(activeTab).DisplayName;
            HeaderAccentDot.Fill = _viewModel.Timer.AccentBrush;
            SessionSwitcherButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            HeaderTitleText.Text = NotchNavigationCatalog.Get(activeTab).DisplayName;
            HeaderAccentDot.Fill = (Brush)FindResource("MoxiAccentBrush");
            SessionSwitcherButton.Visibility = Visibility.Collapsed;
        }

        UpdateMediaProgressTimer();
        UpdateFocusVisualTimer();
        UpdatePlaybackBarsAnimation();
        UpdateMonitorSampling();
    }

    private void UpdateMediaProgressTimer()
    {
        var shouldRun = MediaActivityPolicy.ShouldRunProgressTimer(
            isVisible: IsVisible,
            isSystemSuspended: _isSystemSuspended || _isSessionLocked,
            isDisplayOn: _displayPowerMonitor.IsDisplayOn,
            hasActiveMedia: _viewModel.Media.HasActiveMedia,
            isPlaying: _viewModel.Media.IsPlaying,
            isExpandedOrExpanding: _viewModel.StateMachine.IsExpandedOrExpanding);

        if (shouldRun)
        {
            _viewModel.Media.RefreshProgress(DateTimeOffset.UtcNow);
            if (!_mediaProgressTimer.IsEnabled)
            {
                _mediaProgressTimer.Start();
            }
        }
        else if (_mediaProgressTimer.IsEnabled)
        {
            _mediaProgressTimer.Stop();
        }
    }

    private void UpdatePlaybackBarsAnimation()
    {
        var shouldAnimate = MediaActivityPolicy.ShouldAnimatePlaybackBars(
            isVisible: IsVisible,
            isSystemSuspended: _isSystemSuspended || _isSessionLocked,
            isDisplayOn: _displayPowerMonitor.IsDisplayOn,
            hasActiveMedia: _viewModel.Media.HasActiveMedia,
            isPlaying: _viewModel.Media.IsPlaying,
            isExpandedOrExpanding: _viewModel.StateMachine.IsExpandedOrExpanding,
            reduceMotion: _viewModel.ReduceMotion);

        PlaybackBars.Opacity = _viewModel.Media.IsPlaying ? 1.0 : 0.42;

        if (shouldAnimate && !_barsAnimating)
        {
            _barsAnimating = true;
            AnimateBarScale(Bar1Scale, 0.36, 1.0, 420);
            AnimateBarScale(Bar2Scale, 0.42, 1.0, 340);
            AnimateBarScale(Bar3Scale, 0.40, 1.0, 480);
        }
        else if (!shouldAnimate && _barsAnimating)
        {
            StopPlaybackBars();
        }
    }

#if DEBUG
    internal bool IsAnimating => _animating;

    internal string GetGeometryDiagnostics()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var bounds = NotchSurface.Data?.Bounds ?? Rect.Empty;
        return $"persisted={_viewModel.CurrentSettings.Appearance.CollapsedWidth}x{_viewModel.CurrentSettings.Appearance.CollapsedHeight};"
            + $"vm={_viewModel.CollapsedWidth}x{_viewModel.CollapsedHeight};"
            + $"surface={bounds.Width:0.#}x{bounds.Height:0.#};"
            + $"collapsedLayer={CollapsedLayer.ActualWidth:0.#}x{CollapsedLayer.ActualHeight:0.#};"
            + $"current={_currentWidth:0.#}x{_currentHeight:0.#};"
            + $"state={_viewModel.StateMachine.CurrentState};"
            + $"animating={_animating};"
            + $"dpi={dpi.DpiScaleX:0.##}x{dpi.DpiScaleY:0.##}";
    }
#endif

    private static SineEase CreateFrozenSineEase()
    {
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        ease.Freeze();
        return ease;
    }

    private static void AnimateBarScale(ScaleTransform transform, double fromScale, double toScale, int durationMs)
    {
        var anim = new DoubleAnimation(fromScale, toScale, TimeSpan.FromMilliseconds(durationMs))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = BarEase,
        };
        Timeline.SetDesiredFrameRate(anim, 30);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void StopPlaybackBars()
    {
        _barsAnimating = false;
        Bar1Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Bar2Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Bar3Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        Bar1Scale.ScaleY = 0.55;
        Bar2Scale.ScaleY = 0.78;
        Bar3Scale.ScaleY = 0.58;
    }

    private static readonly CubicEase WidgetSwitchEase = CreateFrozenCubicEase();

    private static CubicEase CreateFrozenCubicEase()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    private UIElement GetActiveWidgetElement(NotchTab tab, bool hasMedia) => tab switch
    {
        NotchTab.Media when hasMedia => MediaPlayer,
        NotchTab.Clipboard => ClipboardPanel,
        NotchTab.Shelf => ShelfPanel,
        NotchTab.Notes => NotesPanel,
        NotchTab.Timer => TimerPanel,
        NotchTab.Calendar => CalendarPanel,
        NotchTab.Monitor => MonitorPanel,
        _ => ExpandedClockContent,
    };

    private void ClearWidgetSwitchAnimations()
    {
        if (_lastAnimatedWidgetElement is null)
        {
            return;
        }

        _lastAnimatedWidgetElement.BeginAnimation(OpacityProperty, null);
        _lastAnimatedWidgetElement.Opacity = 1.0;
        if (_lastAnimatedWidgetElement.RenderTransform is TranslateTransform tt)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.X = 0.0;
        }

        _lastAnimatedWidgetElement = null;
    }

    private void AnimateWidgetSwitch(NotchTab fromTab, NotchTab toTab)
    {
        ClearWidgetSwitchAnimations();
        if (fromTab == toTab || !IsVisible)
        {
            return;
        }

        var mode = _viewModel.EffectiveMotionMode;
        var durationMs = MotionTokens.ResolveDurationMs(MotionTokens.WidgetSwitchMs, mode);
        if (durationMs <= 0.0)
        {
            return;
        }

        var target = GetActiveWidgetElement(toTab, _viewModel.Media.HasActiveMedia);
        _lastAnimatedWidgetElement = target;

        var travel = MotionTokens.ResolveTravelDip(MotionTokens.WidgetSwitchTravelDip, mode);
        var direction = (int)toTab >= (int)fromTab ? 1.0 : -1.0;
        var offsetX = travel * direction;

        if (target.RenderTransform is not TranslateTransform translate)
        {
            translate = new TranslateTransform();
            target.RenderTransform = translate;
        }

        var duration = TimeSpan.FromMilliseconds(durationMs);
        var opacityAnim = new DoubleAnimation(0.65, 1.0, duration) { EasingFunction = WidgetSwitchEase };
        var slideAnim = new DoubleAnimation(offsetX, 0.0, duration) { EasingFunction = WidgetSwitchEase };

        target.BeginAnimation(OpacityProperty, opacityAnim);
        translate.BeginAnimation(TranslateTransform.XProperty, slideAnim);
    }

    private void OnDisplayPowerChanged(object? sender, bool isDisplayOn)
    {
        Dispatcher.Invoke(() =>
        {
            if (!isDisplayOn)
            {
                SettleMotionImmediately();
            }

            UpdateMediaProgressTimer();
            UpdatePlaybackBarsAnimation();
            UpdateMonitorSampling();
        });
    }

    private void OnWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
        {
            _viewModel.Calendar.SyncToday();
        }
        else
        {
            SettleMotionImmediately();
        }

        UpdateMediaProgressTimer();
        UpdateFocusVisualTimer();
        UpdatePlaybackBarsAnimation();
        UpdateMonitorSampling();
    }

    private void OnSystemSuspended(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _isSystemSuspended = true;
            SettleMotionImmediately();
            UpdateMediaProgressTimer();
            UpdatePlaybackBarsAnimation();
            UpdateMonitorSampling();
        });
    }

    private void OnSystemResumed(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _isSystemSuspended = false;
            HandleWakeOrUnlock();
        });
    }

    private void OnSessionLocked(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _isSessionLocked = true;
            SettleMotionImmediately();
            UpdateMediaProgressTimer();
            UpdatePlaybackBarsAnimation();
            UpdateMonitorSampling();
        });
    }

    private void OnSessionUnlocked(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            _isSessionLocked = false;
            HandleWakeOrUnlock();
        });
    }

    private void HandleWakeOrUnlock()
    {
        RepositionOnSelectedMonitor();
        _fullscreenService?.UpdateTargetMonitor(_lastMonitorDeviceName);
        _viewModel.Calendar.SyncToday();
        _viewModel.Timer.HandleSystemResumed();
        _ = _viewModel.Media.RefreshAsync();
        UpdateFocusVisualTimer();
        UpdateMediaProgressTimer();
        UpdatePlaybackBarsAnimation();
        UpdateMonitorSampling();
    }

    private void OnEffectiveThemeChanged(object? sender, bool isDark)
    {
        if (_isExiting || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
        {
            return;
        }

        void Apply()
        {
            if (_isExiting || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            {
                return;
            }

            _viewModel.Media.SetHighContrast(_themeService.IsHighContrastActive);
            _viewModel.Timer.RefreshThemeBrushes();
            if (IsInitialized)
            {
                SyncMediaPresentation();
            }
        }

        if (Dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            _ = Dispatcher.BeginInvoke(Apply);
        }
    }

    private async void OnSessionSwitcherClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        var generation = ++_sessionSwitcherGeneration;
        CancelSessionSwitcherRefresh();

        var cts = new CancellationTokenSource();
        _sessionSwitcherRefreshCts = cts;
        var token = cts.Token;
        Task? refreshTask = null;

        try
        {
            refreshTask = _viewModel.Media.RefreshAsync(token);
            if (!refreshTask.IsCompleted)
            {
                await Task.WhenAny(refreshTask, Task.Delay(120, token));
            }
            else
            {
                await refreshTask;
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (token.IsCancellationRequested || generation != _sessionSwitcherGeneration)
            {
                if (refreshTask is not null)
                {
                    await ObserveAndDisposeSessionSwitcherRefreshAsync(refreshTask, cts);
                }
                else
                {
                    ClearAndDisposeSessionSwitcherCts(cts);
                }

                return;
            }
        }

        if (!Dispatcher.CheckAccess())
        {
            await Dispatcher.InvokeAsync(() => CompleteSessionSwitcherOpen(generation, token));
        }
        else
        {
            CompleteSessionSwitcherOpen(generation, token);
        }

        if (refreshTask is not null)
        {
            await ObserveAndDisposeSessionSwitcherRefreshAsync(refreshTask, cts);
        }
        else
        {
            ClearAndDisposeSessionSwitcherCts(cts);
        }
    }

    private async Task ObserveAndDisposeSessionSwitcherRefreshAsync(Task refreshTask, CancellationTokenSource cts)
    {
        try
        {
            await refreshTask;
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Expected when a newer session-switcher open, menu close, or shutdown cancels or outlives a refresh.
        }
        finally
        {
            ClearAndDisposeSessionSwitcherCts(cts);
        }
    }

    private void ClearAndDisposeSessionSwitcherCts(CancellationTokenSource cts)
    {
        if (ReferenceEquals(_sessionSwitcherRefreshCts, cts))
        {
            _sessionSwitcherRefreshCts = null;
        }

        cts.Dispose();
    }

    private void CompleteSessionSwitcherOpen(long generation, CancellationToken token)
    {
        if (token.IsCancellationRequested || generation != _sessionSwitcherGeneration || _isExiting)
        {
            return;
        }

        _lastSessionMenuSignature = null;
        if (!PopulateSessionMenuItems())
        {
            return;
        }

        _openedSessionMenuGeneration = generation;
        SessionMenu.PlacementTarget = SessionSwitcherButton;
        SessionMenu.Closed -= OnSessionMenuClosed;
        SessionMenu.Closed += OnSessionMenuClosed;
        SessionMenu.IsOpen = true;
    }

    private bool PopulateSessionMenuItems()
    {
        var sessions = _viewModel.Media.AvailableSessions;
        if (sessions.Count == 0)
        {
            _lastSessionMenuSignature = null;
            if (SessionMenu.IsOpen)
            {
                SessionMenu.IsOpen = false;
            }

            return false;
        }

        var signature = string.Join(
            "|",
            sessions.Select(static s => $"{s.SessionId}\t{s.SourceName}\t{(int)s.State}\t{s.IsCurrent}\t{s.TrackTitle}"));
        if (string.Equals(_lastSessionMenuSignature, signature, StringComparison.Ordinal))
        {
            return SessionMenu.Items.Count > 0;
        }

        _lastSessionMenuSignature = signature;
        string? focusedSessionId = null;
        if (SessionMenu.IsOpen)
        {
            foreach (var existing in SessionMenu.Items.OfType<MenuItem>())
            {
                if (existing.IsKeyboardFocused && existing.Tag is string id)
                {
                    focusedSessionId = id;
                    break;
                }
            }
        }

        SessionMenu.Items.Clear();
        MenuItem? itemToFocus = null;
        foreach (var session in sessions)
        {
            var stateText = session.State == MediaPlaybackState.Playing ? "Playing" : "Paused";
            var label = string.IsNullOrWhiteSpace(session.TrackTitle)
                ? $"{session.SourceName} ({stateText})"
                : $"{session.SourceName} — {session.TrackTitle}";
            var item = new MenuItem
            {
                Header = session.IsCurrent ? $"●  {label}" : label,
                Style = (Style)FindResource("MoxiMenuItemStyle"),
                Tag = session.SessionId,
            };
            System.Windows.Automation.AutomationProperties.SetName(
                item,
                $"{session.SourceName}, {stateText}{(session.IsCurrent ? ", active" : string.Empty)}");
            item.Click += async (_, _) =>
            {
                if (item.Tag is string id)
                {
                    await _viewModel.Media.SelectSessionAsync(id);
                }
            };
            SessionMenu.Items.Add(item);

            if (focusedSessionId is not null
                && string.Equals(session.SessionId, focusedSessionId, StringComparison.OrdinalIgnoreCase))
            {
                itemToFocus = item;
            }
        }

        if (focusedSessionId is not null)
        {
            (itemToFocus ?? SessionMenu.Items.OfType<MenuItem>().FirstOrDefault())?.Focus();
        }

        return SessionMenu.Items.Count > 0;
    }

    private void OnSessionMenuClosed(object sender, RoutedEventArgs e)
    {
        // Ignore stale Closed notifications from a previous menu opening when a newer menu is open.
        if (SessionMenu.IsOpen)
        {
            return;
        }

        SessionMenu.Closed -= OnSessionMenuClosed;
        if (_openedSessionMenuGeneration == _sessionSwitcherGeneration)
        {
            CancelSessionSwitcherRefresh();
        }

        _lastSessionMenuSignature = null;
        if (SessionSwitcherButton.IsVisible)
        {
            SessionSwitcherButton.Focus();
        }
    }

    private void CancelSessionSwitcherRefresh()
    {
        var cts = Interlocked.Exchange(ref _sessionSwitcherRefreshCts, null);
        cts?.Cancel();
    }

    private void AnimateSurface(double toWidth, double toHeight, double toRadius, bool expanding, bool isTabResizeOnly = false)
    {
        if (!expanding)
        {
            CollapsedLayer.Width = toWidth;
            CollapsedLayer.Height = toHeight;
        }

        var fullSpanWidth = Math.Abs(ExpandedWidth - _viewModel.CollapsedWidth);
        var fullSpanHeight = Math.Abs(GetTargetExpandedHeight() - _viewModel.CollapsedHeight);

        var needsLoop = _motion.BeginTransition(
            toWidth,
            toHeight,
            toRadius,
            expanding,
            _viewModel.EffectiveMotionMode,
            fullSpanWidth,
            fullSpanHeight,
            isTabResizeOnly);

        if (!needsLoop)
        {
            StopRenderingLoop();
            ApplyMotionState(
                _motion.CurrentWidth,
                _motion.CurrentHeight,
                _motion.CurrentRadius,
                _motion.CollapsedOpacity,
                _motion.ExpandedOpacity,
                _motion.IsExpandedLayerVisible);

            if (!isTabResizeOnly)
            {
                if (expanding && _viewModel.StateMachine.CurrentState == NotchState.Expanding)
                {
                    _viewModel.StateMachine.CompleteExpandAnimation();
                }
                else if (!expanding && _viewModel.StateMachine.CurrentState == NotchState.Collapsing)
                {
                    _viewModel.StateMachine.CompleteCollapseAnimation();
                }
            }

            return;
        }

        if (expanding)
        {
            ExpandedLayer.Visibility = Visibility.Visible;
        }

        if (!_animating)
        {
            _animating = true;
            CompositionTarget.Rendering += OnAnimationFrame;
        }
    }

    private void OnAnimationFrame(object? sender, EventArgs e)
    {
        var step = _motion.Step();
        ApplyMotionState(
            step.Width,
            step.Height,
            step.CornerRadius,
            step.CollapsedOpacity,
            step.ExpandedOpacity,
            step.IsExpandedLayerVisible);

        if (step.CompletedNow && _motion.IsCurrentToken(step.Token))
        {
            StopRenderingLoop();
            if (step.Expanding && _viewModel.StateMachine.CurrentState == NotchState.Expanding)
            {
                _viewModel.StateMachine.CompleteExpandAnimation();
            }
            else if (!step.Expanding && _viewModel.StateMachine.CurrentState == NotchState.Collapsing)
            {
                _viewModel.StateMachine.CompleteCollapseAnimation();
            }

            // Re-apply latest configured dimensions in case settings changed mid-animation.
            ApplyCurrentNotchGeometry();
        }
    }

    private void ApplyMotionState(
        double width,
        double height,
        double radius,
        double collapsedOpacity,
        double expandedOpacity,
        bool expandedVisible)
    {
        _currentWidth = width;
        _currentHeight = height;
        _currentRadius = radius;
        UpdateNotchGeometry(_currentWidth, _currentHeight, _currentRadius);

        CollapsedLayer.Opacity = collapsedOpacity;
        ExpandedLayer.Opacity = expandedOpacity;
        ExpandedLayer.Visibility = expandedVisible ? Visibility.Visible : Visibility.Collapsed;

        if (_motion.IsAnimating)
        {
            CollapsedLayer.IsHitTestVisible = !_motion.IsExpanding && collapsedOpacity > 0.05;
            ExpandedLayer.IsHitTestVisible = _motion.IsExpanding && expandedVisible && expandedOpacity > 0.05;
        }
        else
        {
            CollapsedLayer.IsHitTestVisible = !expandedVisible;
            ExpandedLayer.IsHitTestVisible = expandedVisible;
        }

        if (_motion.IsAnimating && expandedVisible)
        {
            var layerWidth = ExpandedLayer.Width > 0 ? ExpandedLayer.Width : ExpandedWidth;
            var clipW = Math.Clamp(width, 0.0, layerWidth);
            var clipX = Math.Max(0.0, (layerWidth - clipW) * 0.5);
            var clipH = Math.Max(0.0, height);
            _expandedClipGeometry.Rect = new Rect(clipX, 0.0, clipW, clipH);
            if (!ReferenceEquals(ExpandedLayer.Clip, _expandedClipGeometry))
            {
                ExpandedLayer.Clip = _expandedClipGeometry;
            }
        }
        else if (ExpandedLayer.Clip is not null)
        {
            ExpandedLayer.Clip = null;
        }
    }

    public void SettleMotionImmediately()
    {
        ClearWidgetSwitchAnimations();
        MediaPlayer.SettleArtworkTransition();
        StopRenderingLoop();
        var expanded = _viewModel.StateMachine.IsExpandedOrExpanding;
        var targetW = expanded ? ExpandedWidth : _collapsedTargetWidth;
        var targetH = expanded ? GetTargetExpandedHeight() : _viewModel.CollapsedHeight;
        var targetR = expanded ? _viewModel.ExpandedCornerRadius : _viewModel.CollapsedCornerRadius;

        if (!expanded)
        {
            CollapsedLayer.Width = targetW;
            CollapsedLayer.Height = targetH;
        }

        _motion.SettleImmediately(targetW, targetH, targetR, expanded);
        ApplyMotionState(
            _motion.CurrentWidth,
            _motion.CurrentHeight,
            _motion.CurrentRadius,
            _motion.CollapsedOpacity,
            _motion.ExpandedOpacity,
            _motion.IsExpandedLayerVisible);

        if (_viewModel.StateMachine.CurrentState == NotchState.Expanding)
        {
            _viewModel.StateMachine.CompleteExpandAnimation();
        }
        else if (_viewModel.StateMachine.CurrentState == NotchState.Collapsing)
        {
            _viewModel.StateMachine.CompleteCollapseAnimation();
        }
    }

    public MotionLifecycleStats GetMotionStats() => _motion.GetStats();

    public (double LastFrameIntervalMs, double MaxFrameIntervalMs, int ActiveFrameCount) GetFramePacingDiagnostics() =>
        (_motion.LastFrameIntervalMs, _motion.MaxFrameIntervalMs, _motion.ActiveFrameCount);

    public void SetFrameIntervalListener(Action<double>? listener)
    {
        _motion.FrameIntervalRecorded -= OnFrameIntervalForward;
        _frameIntervalListener = listener;
        if (listener is not null)
        {
            _motion.FrameIntervalRecorded += OnFrameIntervalForward;
        }
    }

    private Action<double>? _frameIntervalListener;

    private void OnFrameIntervalForward(double intervalMs) => _frameIntervalListener?.Invoke(intervalMs);

    private void StopRenderingLoop()
    {
        if (_animating)
        {
            CompositionTarget.Rendering -= OnAnimationFrame;
            _animating = false;
        }
    }

    /// <summary>
    /// Builds a symmetrical top-attached Signature notch path using <see cref="NotchGeometrySpec"/>
    /// and caches identical geometry keys to avoid redundant allocations.
    /// </summary>
    private void UpdateNotchGeometry(double bodyWidth, double height, double radius)
    {
        var metrics = NotchGeometrySpec.CalculateSignatureGeometry(bodyWidth, height, radius, ShoulderWidth);
        var key = (metrics.BodyWidth, metrics.Height, metrics.CornerRadius);
        if (_lastGeometryKey == key && NotchSurface.Data is not null)
        {
            return;
        }

        _lastGeometryKey = key;
        var s = metrics.ShoulderWidth;
        var r = metrics.CornerRadius;
        var totalWidth = metrics.TotalWidth;

        if (_reusableNotchGeometry is null)
        {
            _segTop = new LineSegment(new Point(totalWidth, 0), false);
            _segRightShoulder = new BezierSegment(
                new Point(metrics.RightShoulderP1.X, metrics.RightShoulderP1.Y),
                new Point(metrics.RightShoulderP2.X, metrics.RightShoulderP2.Y),
                new Point(metrics.RightShoulderEnd.X, metrics.RightShoulderEnd.Y),
                false);
            _segRightWall = new LineSegment(new Point(totalWidth - s, metrics.Height - r), false);
            _segBottomRight = new ArcSegment(new Point(totalWidth - s - r, metrics.Height), new Size(r, r), 0, false, SweepDirection.Clockwise, false);
            _segBottom = new LineSegment(new Point(s + r, metrics.Height), false);
            _segBottomLeft = new ArcSegment(new Point(s, metrics.Height - r), new Size(r, r), 0, false, SweepDirection.Clockwise, false);
            _segLeftWall = new LineSegment(new Point(s, s), false);
            _segLeftShoulder = new BezierSegment(
                new Point(metrics.LeftShoulderP1.X, metrics.LeftShoulderP1.Y),
                new Point(metrics.LeftShoulderP2.X, metrics.LeftShoulderP2.Y),
                new Point(metrics.LeftShoulderEnd.X, metrics.LeftShoulderEnd.Y),
                false);

            _reusableNotchFigure = new PathFigure
            {
                StartPoint = new Point(0, 0),
                IsClosed = true,
                IsFilled = true,
                Segments =
                {
                    _segTop,
                    _segRightShoulder,
                    _segRightWall,
                    _segBottomRight,
                    _segBottom,
                    _segBottomLeft,
                    _segLeftWall,
                    _segLeftShoulder,
                },
            };
            _reusableNotchGeometry = new PathGeometry([_reusableNotchFigure]);
            NotchSurface.Data = _reusableNotchGeometry;
            return;
        }

        _segTop!.Point = new Point(totalWidth, 0);
        _segRightShoulder!.Point1 = new Point(metrics.RightShoulderP1.X, metrics.RightShoulderP1.Y);
        _segRightShoulder.Point2 = new Point(metrics.RightShoulderP2.X, metrics.RightShoulderP2.Y);
        _segRightShoulder.Point3 = new Point(metrics.RightShoulderEnd.X, metrics.RightShoulderEnd.Y);
        _segRightWall!.Point = new Point(totalWidth - s, metrics.Height - r);
        _segBottomRight!.Point = new Point(totalWidth - s - r, metrics.Height);
        _segBottomRight.Size = new Size(r, r);
        _segBottom!.Point = new Point(s + r, metrics.Height);
        _segBottomLeft!.Point = new Point(s, metrics.Height - r);
        _segBottomLeft.Size = new Size(r, r);
        _segLeftWall!.Point = new Point(s, s);
        _segLeftShoulder!.Point1 = new Point(metrics.LeftShoulderP1.X, metrics.LeftShoulderP1.Y);
        _segLeftShoulder.Point2 = new Point(metrics.LeftShoulderP2.X, metrics.LeftShoulderP2.Y);
        _segLeftShoulder.Point3 = new Point(metrics.LeftShoulderEnd.X, metrics.LeftShoulderEnd.Y);
    }

    private void RepositionOnSelectedMonitor()
    {
        if (_isRepositioning)
        {
            return;
        }

        var displays = _windowService.GetDisplays();
        var activeDeviceName = _windowService is WindowsPlatformWindowService
            ? WindowsPlatformWindowService.GetActiveMonitorDeviceName()
            : null;
        var settings = _viewModel.CurrentSettings;
        var monitor = DisplaySelectionPolicy.ResolveDisplay(
            displays,
            settings.MonitorMode,
            settings.PreferredMonitorDeviceName,
            activeDeviceName);
        if (monitor is null)
        {
            return;
        }

        _lastMonitorDeviceName = monitor.DeviceName;
        _fullscreenService?.UpdateTargetMonitor(_lastMonitorDeviceName);
        var previousAvailableWidth = _availableCollapsedBodyWidth;
        _availableCollapsedBodyWidth = DisplaySelectionPolicy.CalculateAvailableCollapsedBodyWidth(
            monitor,
            HostWidthDip,
            ShoulderWidth,
            settings.Behavior.HorizontalPosition,
            settings.Behavior.HorizontalOffsetDip);

        _isRepositioning = true;
        try
        {
            var visibleTotalWidth = (_viewModel.StateMachine.IsExpandedOrExpanding
                ? ExpandedWidth
                : _collapsedTargetWidth) + (ShoulderWidth * 2.0);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var (x, y, width, height) = DisplaySelectionPolicy.CalculatePhysicalPlacement(
                    monitor,
                    HostWidthDip,
                    HostHeightDip,
                    settings.Behavior.HorizontalPosition,
                    settings.Behavior.HorizontalOffsetDip,
                    visibleWidthDip: visibleTotalWidth);

                if (WindowsPlatformWindowService.SetWindowPositionPhysical(this, x, y, width, height))
                {
                    return;
                }
            }

            var placement = DisplaySelectionPolicy.CalculatePlacement(
                monitor,
                HostWidthDip,
                HostHeightDip,
                settings.Behavior.HorizontalPosition,
                settings.Behavior.HorizontalOffsetDip,
                visibleWidthDip: visibleTotalWidth);
            Left = placement.Left;
            Top = placement.Top;
            Width = placement.Width;
            Height = placement.Height;
        }
        finally
        {
            _isRepositioning = false;
            if (IsInitialized && Math.Abs(_availableCollapsedBodyWidth - previousAvailableWidth) > 0.5)
            {
                SyncMediaPresentation();
            }
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_isRepositioning)
        {
            RepositionOnSelectedMonitor();
        }
        _trayIconService.RefreshAdaptiveIcon();
    }

    private IntPtr OnMainWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && unchecked((uint)msg) == _taskbarCreatedMessage && !_isExiting)
        {
            var restored = _trayIconService.RecoverAfterTaskbarCreated(
                isVisible: IsVisible,
                isPinned: _viewModel.StateMachine.IsPinned,
                hoverToExpand: _viewModel.HoverToExpand);

            if (!restored && !IsVisible)
            {
                _visibilityPolicy.RequestExplicitShow();
                ApplyEffectiveVisibility();
            }
        }

        return IntPtr.Zero;
    }

    private void SyncShortcutHint()
    {
        if (_shortcutService is not null)
        {
            var gesture = _shortcutService.GetDisplayGesture(ShortcutAction.ToggleExpand);
            _viewModel.ShortcutHintText = string.IsNullOrEmpty(gesture) ? "Shortcut unassigned" : gesture;
        }
    }

    private void OnFullscreenChanged(object? sender, bool isFullscreen)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_isExiting)
            {
                return;
            }

            _visibilityPolicy.SetFullscreenSuppressed(isFullscreen && _viewModel.CurrentSettings.Behavior.HideInFullscreen);
            ApplyEffectiveVisibility();
        });
    }

    private void ApplyEffectiveVisibility()
    {
        var shouldShow = _visibilityPolicy.ShouldBeVisible;
        if (shouldShow && !IsVisible)
        {
            Show();
        }
        else if (!shouldShow && IsVisible)
        {
            Hide();
        }

        _trayIconService.UpdateState(shouldShow, _viewModel.StateMachine.IsPinned, _viewModel.HoverToExpand);
    }

    private void HandleShortcutAction(ShortcutAction action)
    {
        if (_settingsWindowService.IsRecordingShortcut)
        {
            return;
        }

        switch (action)
        {
            case ShortcutAction.ToggleExpand:
                if (!IsVisible)
                {
                    _visibilityPolicy.RequestExplicitShow();
                    ApplyEffectiveVisibility();
                }

                HandleGlobalHotkey();
                break;
            case ShortcutAction.ToggleVisibility:
                if (_visibilityPolicy.ShouldBeVisible)
                {
                    _visibilityPolicy.SetUserHidden(true);
                }
                else
                {
                    _visibilityPolicy.RequestExplicitShow();
                }

                ApplyEffectiveVisibility();
                break;
            case ShortcutAction.TogglePin:
                if (!IsVisible)
                {
                    _visibilityPolicy.RequestExplicitShow();
                    ApplyEffectiveVisibility();
                }

                _viewModel.StateMachine.TogglePin();
                break;
            case ShortcutAction.OpenSettings:
                _settingsWindowService.Show(SettingsSectionId.General);
                break;
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() =>
        {
            RepositionOnSelectedMonitor();
            _trayIconService.RefreshAdaptiveIcon();
        });
    }

    private void HandleGlobalHotkey()
    {
        if (!IsVisible)
        {
            Show();
            RepositionOnSelectedMonitor();
        }

        _viewModel.StateMachine.ToggleExpand();
        if (_viewModel.StateMachine.IsExpandedOrExpanding)
        {
            OverlayWindowHelper.ActivateForKeyboard(this);
            if (!IsKeyboardFocusWithin)
            {
                PinButton.Focus();
            }
        }

        _trayIconService.UpdateState(IsVisible, _viewModel.StateMachine.IsPinned, _viewModel.HoverToExpand);
    }

    private void ToggleVisibility()
    {
        if (IsVisible)
        {
            Hide();
        }
        else
        {
            Show();
            RepositionOnSelectedMonitor();
            OverlayWindowHelper.ApplyOverlayStyles(this, noActivate: true);
        }

        _trayIconService.UpdateState(IsVisible, _viewModel.StateMachine.IsPinned, _viewModel.HoverToExpand);
    }

    private async Task ToggleHoverAsync()
    {
        await _viewModel.SetHoverToExpandAsync(!_viewModel.HoverToExpand);
        SyncMenuLabels();
        _trayIconService.UpdateState(IsVisible, _viewModel.StateMachine.IsPinned, _viewModel.HoverToExpand);
    }

    private void SyncMenuLabels()
    {
        MenuPinItem.Header = _viewModel.StateMachine.IsPinned ? "Unpin notch" : "Pin notch";
        MenuHoverItem.Header = _viewModel.HoverToExpand ? "Disable hover expansion" : "Enable hover expansion";
    }

    private void OnMenuPinClick(object sender, RoutedEventArgs e) => _viewModel.StateMachine.TogglePin();

    private void OnMenuToggleHoverClick(object sender, RoutedEventArgs e) => _ = ToggleHoverAsync();

    private void OnMenuSettingsClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        _settingsWindowService.Show(SettingsSectionId.General);
    }

    private void OnMenuHideClick(object sender, RoutedEventArgs e) => ToggleVisibility();

    private void OnMenuExitClick(object sender, RoutedEventArgs e) => ExitApplication();

    private void ExitApplication()
    {
        if (_isShutdownInProgress)
        {
            return;
        }

        _ = ExitApplicationAsync();
    }

    private Task<bool> ExitApplicationAsync() => ExitApplicationCoreAsync(shutdownApplication: true);

    internal async Task<bool> ExitApplicationCoreAsync(bool shutdownApplication = true)
    {
        if (_isShutdownInProgress)
        {
            return false;
        }

        _isShutdownInProgress = true;
        try
        {
            var canExit = await ShutdownCoordinator.RunAsync(
                hasUnsavedNotes: () => _viewModel.Notes.HasUnsavedChanges,
                flushNotesAsync: () => _viewModel.Notes.FlushPendingSaveAsync(),
                promptNotesFailure: () => PromptShutdownChoice(
                    "Moxi could not save your Quick Notes locally.\n\nYes: Retry saving\nNo: Exit and discard unsaved notes\nCancel: Keep Moxi open",
                    "Unsaved Quick Notes"),
                flushTimerAsync: () => _viewModel.Timer.FlushPendingSavesAsync(),
                promptTimerFailure: () => PromptShutdownChoice(
                    "Moxi could not save your Focus Timer state locally.\n\nYes: Retry saving\nNo: Exit without saving timer state\nCancel: Keep Moxi open",
                    "Unsaved Focus Timer"),
                cancelTimerShutdown: () => _viewModel.Timer.CancelShutdown(),
                flushSettingsAsync: () => _settingsWindowService.FlushPendingAsync(),
                promptSettingsFailureAsync: async () =>
                {
                    var choice = PromptShutdownChoice(
                        "Moxi could not save your Settings locally.\n\nYes: Retry saving\nNo: Exit and discard unsaved settings\nCancel: Keep Moxi open",
                        "Unsaved Settings");
                    if (choice == ShutdownFailureChoice.Discard)
                    {
                        var reconcile = await _settingsWindowService.DiscardPendingChangesAsync();
                        while (!reconcile.Succeeded)
                        {
                            var rbChoice = PromptShutdownChoice(
                                $"Moxi could not restore all operating-system settings:\n\n{reconcile.ErrorMessage}\n\nYes: Retry restoring\nNo: Exit anyway\nCancel: Keep Moxi open",
                                "Rollback Failed");
                            if (rbChoice == ShutdownFailureChoice.Cancel)
                            {
                                return ShutdownFailureChoice.Cancel;
                            }

                            if (rbChoice == ShutdownFailureChoice.Discard)
                            {
                                _settingsWindowService.AcknowledgeRollbackFailure();
                                return ShutdownFailureChoice.Discard;
                            }

                            reconcile = await _settingsWindowService.DiscardPendingChangesAsync();
                        }
                    }

                    return choice;
                },
                hasUnsavedSettings: () => _settingsWindowService.HasPendingChanges);

            if (!canExit)
            {
                return false;
            }

            _isExiting = true;
            _lifetimeCts?.Cancel();
            Close();
            if (shutdownApplication)
            {
                Application.Current?.Shutdown(0);
            }

            return true;
        }
        finally
        {
            if (!_isExiting)
            {
                _isShutdownInProgress = false;
            }
        }
    }

    private static ShutdownFailureChoice PromptShutdownChoice(string message, string title) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning) switch
        {
            MessageBoxResult.Yes => ShutdownFailureChoice.Retry,
            MessageBoxResult.No => ShutdownFailureChoice.Discard,
            _ => ShutdownFailureChoice.Cancel,
        };
}
