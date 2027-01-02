using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Moxi.App.Services;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Motion;
using Moxi.Core.Platform;
using Moxi.Platform.Windows;

namespace Moxi.App.Views;

public partial class SettingsWindow : Window
{
    private const double CompactCollapseThresholdDip = 696.0;
    private const double CompactExpandThresholdDip = 704.0;
    private const double InitialCompactThresholdDip = 700.0;

    private readonly SettingsViewModel _viewModel;
    private readonly Action<SettingsWindow> _onClosedCallback;
    private readonly ThemeService? _themeService;
    private readonly IPlatformWindowService? _windowService;
    private bool _allowClose;
    private bool _isFlushingOnClose;
    private bool _isClamping;
    private bool _isClosed;
    private bool _pendingKeyboardSearchNavigation;
    private bool _searchSelectionUpdatePending;
    private int _navigationGeneration;
    private int _widgetFocusGeneration;
    private FrameworkElement? _highlightedDestination;
    private DispatcherTimer? _highlightClearTimer;
    private Point? _widgetDragStart;
    private string? _draggingWidgetId;
    private string? _activeInternalDragWidgetId;
    private long _activeInternalDragLayoutVersion;
    private System.Windows.Controls.Border? _activeInsertionLine;

    public SettingsWindow(
        SettingsViewModel viewModel,
        Action<SettingsWindow> onClosedCallback,
        ThemeService? themeService = null,
        IPlatformWindowService? windowService = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(onClosedCallback);

        _viewModel = viewModel;
        _onClosedCallback = onClosedCallback;
        _themeService = themeService;
        _windowService = windowService;

        InitializeComponent();
        TryApplyWindowIcon();
        DataContext = _viewModel;
        Closing += OnWindowClosing;
        Deactivated += (_, _) => _viewModel.Shortcuts.CancelRecording();
        SearchBox.GotKeyboardFocus += (_, _) => _viewModel.Shortcuts.CancelRecording();
        CompactSearchBox.GotKeyboardFocus += (_, _) => _viewModel.Shortcuts.CancelRecording();
        _viewModel.SearchNavigated += OnSearchNavigated;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        _viewModel.Widgets.WidgetMoved += OnWidgetMoved;
        _viewModel.Widgets.AnnouncementRaised += OnWidgetAnnouncementRaised;
        _viewModel.Shortcuts.AnnouncementRaised += OnShortcutAnnouncementRaised;
        if (_viewModel.Privacy is not null)
        {
            _viewModel.Privacy.AnnouncementRaised += OnPrivacyAnnouncementRaised;
            _viewModel.Privacy.PropertyChanged += OnPrivacyPropertyChanged;
        }
        SourceInitialized += OnWindowSourceInitialized;
        Loaded += (_, _) =>
        {
            UpdateResponsiveNavigation(ActualWidth > 0 ? ActualWidth : Width, isInitial: true);
            UpdateResponsiveHeight(ActualHeight > 0 ? ActualHeight : Height, isInitial: true);
        };
        if (_themeService is not null)
        {
            _themeService.EffectiveThemeChanged += OnEffectiveThemeChanged;
        }

        if (_windowService is not null)
        {
            _windowService.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _windowService.ReducedMotionChanged += OnReducedMotionChanged;
        }

        _viewModel.Appearance.PropertyChanged += OnMotionPreferenceChanged;
        _viewModel.General.PropertyChanged += OnMotionPreferenceChanged;
        UpdateEffectiveMotionMode();
    }

    private void OnMotionPreferenceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppearanceSettingsViewModel.MotionMode)
            or nameof(GeneralSettingsViewModel.RespectReducedMotion))
        {
            UpdateEffectiveMotionMode();
        }
    }

    private void UpdateEffectiveMotionMode()
    {
        var mode = MotionTokens.ResolveMode(
            _viewModel.Appearance.MotionMode,
            _viewModel.General.RespectReducedMotion,
            _windowService?.ShouldReduceMotion() ?? false);
        MotionBehavior.SetEffectiveMode(this, mode);
    }

    public SettingsViewModel ViewModel => _viewModel;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        if (!_isClamping)
        {
            ClampToWorkArea();
        }
    }

    private void OnReducedMotionChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (!_isClosed)
            {
                UpdateEffectiveMotionMode();
            }
        });
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            UpdateEffectiveMotionMode();
            if (!_isClamping && IsLoaded)
            {
                ClampToWorkArea();
            }
        });
    }

    private void ClampToWorkArea()
    {
        if (_isClamping)
        {
            return;
        }

        _isClamping = true;
        try
        {
            if (_windowService is not null
                && WindowsPlatformWindowService.TryGetWindowPhysicalRect(this, out var left, out var top, out var width, out var height))
            {
                var displays = _windowService.GetDisplays();
                if (displays.Count > 0)
                {
                    var monitorDevice = WindowsPlatformWindowService.GetMonitorDeviceNameForWindow(this);
                    var (x, y, w, h, selected) = DisplaySelectionPolicy.CalculateSettingsWindowPlacement(
                        displays,
                        left,
                        top,
                        width,
                        height,
                        preferredWidthDip: double.IsNaN(Width) ? 780 : Width,
                        preferredHeightDip: double.IsNaN(Height) ? 560 : Height,
                        minWidthDip: 640,
                        minHeightDip: 460,
                        preferredDeviceName: monitorDevice);

                    var workWidthDip = selected.EffectiveWorkWidth / selected.EffectiveDpiScaleX;
                    var workHeightDip = selected.EffectiveWorkHeight / selected.EffectiveDpiScaleY;
                    MinWidth = workWidthDip < 640 ? Math.Max(320, workWidthDip) : 640;
                    MinHeight = workHeightDip < 460 ? Math.Max(280, workHeightDip) : 460;

                    if (WindowsPlatformWindowService.SetWindowPositionPhysical(this, x, y, w, h))
                    {
                        return;
                    }
                }
            }

            var workArea = SystemParameters.WorkArea;
            if (workArea.Width <= 0 || workArea.Height <= 0)
            {
                return;
            }

            if (Width > workArea.Width)
            {
                Width = workArea.Width < MinWidth ? workArea.Width : Math.Max(MinWidth, workArea.Width);
            }

            if (Height > workArea.Height)
            {
                Height = workArea.Height < MinHeight ? workArea.Height : Math.Max(MinHeight, workArea.Height);
            }

            Left = Math.Clamp(Left, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
            Top = Math.Clamp(Top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
        }
        finally
        {
            _isClamping = false;
        }
    }

    public void ForceCloseWithoutPrompt()
    {
        _allowClose = true;
        Close();
    }

#if DEBUG
    internal void ScrollContentToBottom()
    {
        UpdateLayout();
        ContentScrollViewer.ScrollToBottom();
    }

    internal void FocusSearchBoxForPreview()
    {
        SearchBox.Focus();
        SearchBox.SelectAll();
    }
#endif

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.Shortcuts.RecordingAction is { } recordingAction)
        {
            if (SearchBox.IsKeyboardFocusWithin || CompactSearchBox.IsKeyboardFocusWithin)
            {
                _viewModel.Shortcuts.CancelRecording();
            }
            else if (e.IsRepeat)
            {
                e.Handled = true;
                return;
            }
            else
            {
                var key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (key == Key.Escape)
                {
                    _viewModel.Shortcuts.CancelRecording();
                    RestoreShortcutFocus(recordingAction);
                    e.Handled = true;
                    return;
                }

                var mods = GetCurrentShortcutModifiers();
                var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                if (Moxi.Core.Shortcuts.ShortcutValidator.IsModifierVirtualKey(vk))
                {
                    _viewModel.Shortcuts.UpdateRecordingModifiers(mods);
                    e.Handled = true;
                    return;
                }

                var gesture = new Moxi.Core.Shortcuts.ShortcutGesture(mods, vk);
                _ = _viewModel.Shortcuts.ApplyRecordedGestureAsync(recordingAction, gesture);
                RestoreShortcutFocus(recordingAction);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            FocusActiveSearchBox();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && (_viewModel.IsSearching || _viewModel.IsCompactSearchOpen))
        {
            _viewModel.SearchText = string.Empty;
            _viewModel.IsCompactSearchOpen = false;
            if (_viewModel.IsCompactNavigation && CompactSearchBox.IsKeyboardFocusWithin)
            {
                CompactSearchButton.Focus();
            }

            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape
            && _viewModel.IsPrivacySelected
            && !_viewModel.IsSearching
            && _viewModel.Privacy is { HasPendingConfirmation: true } privacy)
        {
            privacy.CancelPendingConfirmationCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnWindowPreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_viewModel.Shortcuts.IsRecording)
        {
            _viewModel.Shortcuts.UpdateRecordingModifiers(GetCurrentShortcutModifiers());
        }
    }

    private static Moxi.Core.Shortcuts.ShortcutModifiers GetCurrentShortcutModifiers()
    {
        var mods = Moxi.Core.Shortcuts.ShortcutModifiers.None;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            mods |= Moxi.Core.Shortcuts.ShortcutModifiers.Control;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt)
        {
            mods |= Moxi.Core.Shortcuts.ShortcutModifiers.Alt;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift)
        {
            mods |= Moxi.Core.Shortcuts.ShortcutModifiers.Shift;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Windows) == ModifierKeys.Windows)
        {
            mods |= Moxi.Core.Shortcuts.ShortcutModifiers.Win;
        }

        return mods;
    }

    private void RestoreShortcutFocus(Moxi.Core.Shortcuts.ShortcutAction action)
    {
        var settingId = action switch
        {
            Moxi.Core.Shortcuts.ShortcutAction.ToggleExpand => "shortcuts-toggle",
            Moxi.Core.Shortcuts.ShortcutAction.ToggleVisibility => "shortcuts-visibility",
            Moxi.Core.Shortcuts.ShortcutAction.TogglePin => "shortcuts-pin",
            Moxi.Core.Shortcuts.ShortcutAction.OpenSettings => "shortcuts-settings",
            _ => string.Empty,
        };

        if (string.IsNullOrEmpty(settingId))
        {
            return;
        }

        var container = SettingsNavigation.FindDestinationElement(ContentScrollViewer, settingId);
        if (container is not null)
        {
            _ = SettingsNavigation.FocusDestinationControl(container);
        }
    }

    private void FocusActiveSearchBox()
    {
        if (_viewModel.IsCompactNavigation)
        {
            _viewModel.IsCompactSearchOpen = true;
            UpdateLayout();
            CompactSearchBox.Focus();
            CompactSearchBox.SelectAll();
        }
        else
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }
    }

    private void OnCompactSearchButtonClick(object sender, RoutedEventArgs e)
    {
        _viewModel.IsCompactSearchOpen = true;
        UpdateLayout();
        CompactSearchBox.Focus();
        CompactSearchBox.SelectAll();
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveNavigation(e.NewSize.Width, isInitial: false);
        UpdateResponsiveHeight(e.NewSize.Height, isInitial: false);
    }

    private void UpdateResponsiveHeight(double heightDip, bool isInitial)
    {
        if (heightDip <= 0 || double.IsNaN(heightDip))
        {
            return;
        }

        var wasCompact = _viewModel.Appearance.IsCompactHeight;
        var nextCompact = isInitial
            ? heightDip < 500.0
            : (wasCompact ? heightDip < 504.0 : heightDip < 496.0);
        if (nextCompact != wasCompact)
        {
            _viewModel.Appearance.IsCompactHeight = nextCompact;
        }
    }

    private void UpdateResponsiveNavigation(double widthDip, bool isInitial)
    {
        if (widthDip <= 0 || double.IsNaN(widthDip))
        {
            return;
        }

        var wasCompact = _viewModel.IsCompactNavigation;
        bool nextCompact;
        if (isInitial)
        {
            nextCompact = widthDip < InitialCompactThresholdDip;
        }
        else if (wasCompact)
        {
            nextCompact = widthDip < CompactExpandThresholdDip;
        }
        else
        {
            nextCompact = widthDip < CompactCollapseThresholdDip;
        }

        if (nextCompact == wasCompact)
        {
            return;
        }

        var hadSearchFocus = SearchBox.IsKeyboardFocusWithin || CompactSearchBox.IsKeyboardFocusWithin;
        _viewModel.IsCompactNavigation = nextCompact;
        if (hadSearchFocus)
        {
            _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_isClosed)
                {
                    return;
                }

                if (_viewModel.IsCompactNavigation)
                {
                    _viewModel.IsCompactSearchOpen = true;
                    UpdateLayout();
                    CompactSearchBox.Focus();
                    CompactSearchBox.CaretIndex = CompactSearchBox.Text.Length;
                }
                else
                {
                    SearchBox.Focus();
                    SearchBox.CaretIndex = SearchBox.Text.Length;
                }
            }));
        }
    }

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _viewModel.MoveSearchSelection(1);
                e.Handled = true;
                break;
            case Key.Up:
                _viewModel.MoveSearchSelection(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                if (_viewModel.SearchResults.Count > 0)
                {
                    _pendingKeyboardSearchNavigation = true;
                    _viewModel.OpenSelectedSearchResult();
                }

                e.Handled = true;
                break;
        }
    }

    private void OnSidebarNavPreviewKeyDown(object sender, KeyEventArgs e)
    {
        HandleSidebarArrowNavigation(sender, e, ExpandedNavList, NavAboutButton);
    }

    private void OnCompactSidebarNavPreviewKeyDown(object sender, KeyEventArgs e)
    {
        HandleSidebarArrowNavigation(sender, e, CompactNavList, CompactNavAboutButton);
    }

    private static void HandleSidebarArrowNavigation(
        object sender,
        KeyEventArgs e,
        Panel primaryList,
        RadioButton aboutButton)
    {
        if (e.Key is not (Key.Up or Key.Down or Key.Home or Key.End))
        {
            return;
        }

        var navButtons = new List<RadioButton>(7);
        foreach (var child in primaryList.Children)
        {
            if (child is RadioButton rb && rb.Visibility == Visibility.Visible)
            {
                navButtons.Add(rb);
            }
        }

        if (aboutButton.Visibility == Visibility.Visible)
        {
            navButtons.Add(aboutButton);
        }

        if (navButtons.Count == 0)
        {
            return;
        }

        var currentIndex = sender is RadioButton current ? navButtons.IndexOf(current) : -1;
        var nextIndex = e.Key switch
        {
            Key.Home => 0,
            Key.End => navButtons.Count - 1,
            Key.Up => currentIndex <= 0 ? navButtons.Count - 1 : currentIndex - 1,
            Key.Down => currentIndex < 0 || currentIndex >= navButtons.Count - 1 ? 0 : currentIndex + 1,
            _ => currentIndex,
        };

        if (nextIndex >= 0 && nextIndex < navButtons.Count)
        {
            var target = navButtons[nextIndex];
            target.IsChecked = true;
            target.Focus();
            target.BringIntoView();
            e.Handled = true;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.SelectedSection))
        {
            _navigationGeneration++;
            _widgetFocusGeneration++;
            _pendingKeyboardSearchNavigation = false;
            CancelActiveWidgetDragState();
        }
        else if (e.PropertyName is nameof(SettingsViewModel.SearchText))
        {
            if (_viewModel.IsSearching)
            {
                _navigationGeneration++;
                _widgetFocusGeneration++;
                _pendingKeyboardSearchNavigation = false;
                CancelActiveWidgetDragState();
            }

            QueueSearchResultSelectionVisualsUpdate();
        }
        else if (e.PropertyName is nameof(SettingsViewModel.SelectedSearchIndex))
        {
            QueueSearchResultSelectionVisualsUpdate();
        }
    }

    private void QueueSearchResultSelectionVisualsUpdate()
    {
        if (_searchSelectionUpdatePending || _isClosed)
        {
            return;
        }

        _searchSelectionUpdatePending = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _searchSelectionUpdatePending = false;
            UpdateSearchResultSelectionVisuals();
        }));
    }

    private void UpdateSearchResultSelectionVisuals()
    {
        if (_isClosed || !_viewModel.IsSearching)
        {
            return;
        }

        var selectedItem = _viewModel.SelectedSearchResult;
        var buttons = new List<Button>();
        CollectSearchResultButtons(GroupedSearchResultsControl, buttons);
        foreach (var button in buttons)
        {
            var isSelected = selectedItem is not null && ReferenceEquals(button.CommandParameter, selectedItem);
            SettingsNavigation.SetIsHighlighted(button, isSelected);
            if (isSelected)
            {
                button.BringIntoView();
            }
        }
    }

    private static void CollectSearchResultButtons(DependencyObject root, List<Button> results)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button { CommandParameter: SettingsSearchItem } btn)
            {
                results.Add(btn);
            }
            else
            {
                CollectSearchResultButtons(child, results);
            }
        }
    }

    private void OnSearchNavigated(object? sender, SettingsSearchNavigationEventArgs e)
    {
        var moveFocus = _pendingKeyboardSearchNavigation;
        _pendingKeyboardSearchNavigation = false;
        var generation = ++_navigationGeneration;

        _ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (_isClosed
                || generation != _navigationGeneration
                || _viewModel.IsSearching
                || _viewModel.SelectedSection != e.Item.Section)
            {
                return;
            }

            UpdateLayout();
            var destination = SettingsNavigation.FindDestinationElement(ContentScrollViewer, e.Item.Id);
            if (destination is null)
            {
                return;
            }

            destination.BringIntoView();
            ApplyTemporaryDestinationHighlight(destination);

            if (moveFocus)
            {
                _ = SettingsNavigation.FocusDestinationControl(destination);
            }
        }));
    }

    private void ApplyTemporaryDestinationHighlight(FrameworkElement destination)
    {
        ClearDestinationHighlight();
        _highlightedDestination = destination;
        SettingsNavigation.SetIsHighlighted(destination, true);

        _highlightClearTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(1500),
        };
        _highlightClearTimer.Tick -= OnHighlightClearTick;
        _highlightClearTimer.Tick += OnHighlightClearTick;
        _highlightClearTimer.Stop();
        _highlightClearTimer.Start();
    }

    private void OnHighlightClearTick(object? sender, EventArgs e)
    {
        _highlightClearTimer?.Stop();
        ClearDestinationHighlight();
    }

    private void ClearDestinationHighlight()
    {
        if (_highlightedDestination is not null)
        {
            SettingsNavigation.SetIsHighlighted(_highlightedDestination, false);
            _highlightedDestination = null;
        }
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        _viewModel.Shortcuts.CancelRecording();
        _viewModel.Privacy?.CancelPendingConfirmationCommand.Execute(null);

        if (_allowClose)
        {
            return;
        }

        if (!_viewModel.HasPendingChanges && !_viewModel.HasSaveError)
        {
            return;
        }

        e.Cancel = true;
        if (_isFlushingOnClose)
        {
            return;
        }

        _isFlushingOnClose = true;
        try
        {
            while (true)
            {
                var saved = await _viewModel.FlushPendingAsync();
                if (saved)
                {
                    break;
                }

                var choice = MessageBox.Show(
                    "Moxi could not save your pending settings changes.\n\nYes: Retry saving\nNo: Close and discard unsaved changes\nCancel: Keep Settings open",
                    "Unsaved Settings",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Cancel)
                {
                    return;
                }

                if (choice == MessageBoxResult.No)
                {
                    var reconcile = await _viewModel.DiscardPendingChangesAsync();
                    while (!reconcile.Succeeded)
                    {
                        var rbChoice = MessageBox.Show(
                            $"Moxi could not restore all operating-system settings:\n\n{reconcile.ErrorMessage}\n\nYes: Retry restoring\nNo: Close anyway\nCancel: Keep Settings open",
                            "Rollback Failed",
                            MessageBoxButton.YesNoCancel,
                            MessageBoxImage.Warning);

                        if (rbChoice == MessageBoxResult.Cancel)
                        {
                            return;
                        }

                        if (rbChoice == MessageBoxResult.No)
                        {
                            _viewModel.AcknowledgeRollbackFailure();
                            break;
                        }

                        reconcile = await _viewModel.DiscardPendingChangesAsync();
                    }

                    break;
                }
            }

            // Never call Close() recursively from inside an active Closing handler.
            _allowClose = true;
            _ = Dispatcher.BeginInvoke(Close);
        }
        finally
        {
            _isFlushingOnClose = false;
        }
    }

    private void TryApplyWindowIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Moxi;component/assets/brand/icons/moxi.ico", UriKind.Absolute));
            if (streamInfo?.Stream is not null)
            {
                using var stream = streamInfo.Stream;
                Icon = System.Windows.Media.Imaging.BitmapFrame.Create(
                    stream,
                    System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat,
                    System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.IO.IOException or UriFormatException)
        {
            // Safe fallback when pack URI resources are unavailable in isolated test hosts.
        }
    }

    private void OnWindowSourceInitialized(object? sender, EventArgs e) =>
        _themeService?.ApplyTitleBarTheme(this);

    private void OnEffectiveThemeChanged(object? sender, bool isDark)
    {
        if (Dispatcher.CheckAccess())
        {
            _themeService?.ApplyTitleBarTheme(this);
        }
        else
        {
            _ = Dispatcher.BeginInvoke(() => _themeService?.ApplyTitleBarTheme(this));
        }
    }

    private void OnWidgetAnnouncementRaised(object? sender, string message)
    {
        if (_isClosed || !_viewModel.IsWidgetsSelected || _viewModel.IsSearching)
        {
            return;
        }

        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(WidgetAnnouncementText);
        peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private UIElement? _privacyConfirmationReturnFocus;

    private void OnPrivacyAnnouncementRaised(object? sender, string message)
    {
        if (_isClosed || !_viewModel.IsPrivacySelected || _viewModel.IsSearching)
        {
            return;
        }

        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(PrivacyAnnouncementText);
        peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void OnPrivacyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isClosed || e.PropertyName != nameof(PrivacySettingsViewModel.HasPendingConfirmation) || _viewModel.Privacy is null)
        {
            return;
        }

        if (_viewModel.Privacy.HasPendingConfirmation)
        {
            _privacyConfirmationReturnFocus = Keyboard.FocusedElement as UIElement;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed
                    || !_viewModel.IsPrivacySelected
                    || _viewModel.IsSearching
                    || _viewModel.Privacy is not { HasPendingConfirmation: true })
                {
                    return;
                }

                ContentScrollViewer.ScrollToTop();
                PrivacyConfirmationBanner.BringIntoView();
                PrivacyConfirmationCancelButton.Focus();
            }, DispatcherPriority.Input);
        }
        else if (_privacyConfirmationReturnFocus is { IsVisible: true, IsEnabled: true } returnTarget)
        {
            _privacyConfirmationReturnFocus = null;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosed
                    && _viewModel.IsPrivacySelected
                    && !_viewModel.IsSearching
                    && returnTarget.IsVisible
                    && returnTarget.IsEnabled)
                {
                    returnTarget.Focus();
                }
            }, DispatcherPriority.Input);
        }
        else
        {
            _privacyConfirmationReturnFocus = null;
        }
    }

    private void OnShortcutAnnouncementRaised(object? sender, string message)
    {
        if (_isClosed || !_viewModel.IsShortcutsSelected || _viewModel.IsSearching)
        {
            return;
        }

        var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(ShortcutsAnnouncementText);
        peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void OnWidgetMoved(object? sender, string widgetId)
    {
        if (_isClosed || string.IsNullOrWhiteSpace(widgetId) || !_viewModel.IsWidgetsSelected || _viewModel.IsSearching)
        {
            return;
        }

        // Capture the active action button synchronously before the layout/visual tree updates.
        var focusedElement = Keyboard.FocusedElement as DependencyObject;
        var sourceActionName = GetFocusedWidgetActionName(focusedElement);
        var initiatedFromWidgetList = sourceActionName is not null || IsDescendantOfAnyWidgetList(focusedElement);
        var isDragCompletion = _activeInternalDragWidgetId is not null;

        if (!initiatedFromWidgetList && !isDragCompletion)
        {
            return;
        }

        var generation = ++_widgetFocusGeneration;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (_isClosed
                || generation != _widgetFocusGeneration
                || !_viewModel.IsWidgetsSelected
                || _viewModel.IsSearching)
            {
                return;
            }

            // Do not steal focus if the user deliberately moved focus outside the widget organizer.
            var currentFocus = Keyboard.FocusedElement as DependencyObject;
            if (currentFocus is not null
                && !ReferenceEquals(currentFocus, this)
                && !IsDescendantOfAnyWidgetList(currentFocus))
            {
                return;
            }

            UpdateLayout();
            if (!TryFindWidgetContainer(widgetId, out var presenter))
            {
                return;
            }

            presenter.ApplyTemplate();
            presenter.UpdateLayout();
            presenter.BringIntoView();

            var targetBtn = ResolveTargetActionButton(presenter, sourceActionName);
            _ = targetBtn?.Focus();
        }));
    }

    private static string? GetFocusedWidgetActionName(DependencyObject? focused) =>
        focused is System.Windows.Controls.Button { Name: { Length: > 0 } name } ? name : null;

    private bool IsDescendantOfAnyWidgetList(DependencyObject? element)
    {
        while (element is not null)
        {
            if (ReferenceEquals(element, PrimaryWidgetsList)
                || ReferenceEquals(element, MoreWidgetsList)
                || ReferenceEquals(element, HiddenWidgetsList))
            {
                return true;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    private bool TryFindWidgetContainer(string widgetId, out ContentPresenter presenter)
    {
        if (TryFindInItemsControl(PrimaryWidgetsList, _viewModel.Widgets.PrimaryItems, widgetId, out presenter))
        {
            return true;
        }

        if (TryFindInItemsControl(MoreWidgetsList, _viewModel.Widgets.MoreItems, widgetId, out presenter))
        {
            return true;
        }

        if (TryFindInItemsControl(HiddenWidgetsList, _viewModel.Widgets.HiddenItems, widgetId, out presenter))
        {
            return true;
        }

        presenter = null!;
        return false;
    }

    private static bool TryFindInItemsControl(
        ItemsControl list,
        System.Collections.ObjectModel.ObservableCollection<WidgetLayoutItemViewModel> items,
        string widgetId,
        out ContentPresenter presenter)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].WidgetId, widgetId, StringComparison.OrdinalIgnoreCase))
            {
                if (list.ItemContainerGenerator.ContainerFromIndex(i) is ContentPresenter cp)
                {
                    presenter = cp;
                    return true;
                }

                break;
            }
        }

        presenter = null!;
        return false;
    }

    private static System.Windows.Controls.Button? ResolveTargetActionButton(
        ContentPresenter presenter,
        string? sourceActionName)
    {
        var template = presenter.ContentTemplate;
        if (template is null)
        {
            return null;
        }

        ReadOnlySpan<string> order = sourceActionName switch
        {
            "MoveUpButton" => ["MoveUpButton", "MoveDownButton", "MoveToMoreButton", "MoveToPrimaryButton", "RestoreButton"],
            "MoveDownButton" => ["MoveDownButton", "MoveUpButton", "MoveToMoreButton", "MoveToPrimaryButton", "RestoreButton"],
            "MoveToMoreButton" => ["MoveToPrimaryButton", "MoveDownButton", "MoveUpButton", "MoveToMoreButton", "RestoreButton"],
            "MoveToPrimaryButton" => ["MoveToMoreButton", "MoveDownButton", "MoveUpButton", "MoveToPrimaryButton", "RestoreButton"],
            "HideButton" => ["RestoreButton", "MoveToPrimaryButton", "MoveToMoreButton", "MoveDownButton", "MoveUpButton"],
            "RestoreButton" => ["MoveToPrimaryButton", "MoveToMoreButton", "MoveDownButton", "MoveUpButton", "RestoreButton"],
            _ => ["MoveDownButton", "MoveUpButton", "MoveToMoreButton", "MoveToPrimaryButton", "RestoreButton"],
        };

        for (var i = 0; i < order.Length; i++)
        {
            if (template.FindName(order[i], presenter) is System.Windows.Controls.Button btn
                && btn.Visibility == Visibility.Visible
                && btn.IsEnabled)
            {
                return btn;
            }
        }

        return null;
    }

    private void CancelActiveWidgetDragState()
    {
        _widgetDragStart = null;
        _draggingWidgetId = null;
        _activeInternalDragWidgetId = null;
        _activeInternalDragLayoutVersion = 0;
        ClearInsertionIndicator();
    }

    private void OnWidgetQueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (e.EscapePressed || _isClosed || !_viewModel.IsWidgetsSelected || _viewModel.IsSearching)
        {
            CancelActiveWidgetDragState();
            e.Action = DragAction.Cancel;
            e.Handled = true;
        }
    }

    private void OnWidgetGroupDragLeave(object sender, DragEventArgs e) => ClearInsertionIndicator();

    private void OnWidgetDragHandleDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: WidgetLayoutItemViewModel item } && !item.IsHome && _viewModel.Widgets.CanEdit)
        {
            _widgetDragStart = e.GetPosition(this);
            _draggingWidgetId = item.WidgetId;
        }
    }

    private void OnWidgetDragHandleMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || _widgetDragStart is null || _draggingWidgetId is null)
        {
            _widgetDragStart = null;
            _draggingWidgetId = null;
            return;
        }

        var current = e.GetPosition(this);
        var diff = current - _widgetDragStart.Value;
        if (Math.Abs(diff.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(diff.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var widgetId = _draggingWidgetId;
        _widgetDragStart = null;
        _draggingWidgetId = null;

        var data = new DataObject(WidgetsSettingsViewModel.DragDataFormat, widgetId);
        if (sender is DependencyObject source)
        {
            _activeInternalDragWidgetId = widgetId;
            _activeInternalDragLayoutVersion = _viewModel.Widgets.LayoutVersion;
            try
            {
                _ = DragDrop.DoDragDrop(source, data, DragDropEffects.Move);
            }
            finally
            {
                CancelActiveWidgetDragState();
            }
        }
    }

    private void ClearInsertionIndicator()
    {
        if (_activeInsertionLine is not null)
        {
            _activeInsertionLine.Visibility = Visibility.Collapsed;
            _activeInsertionLine = null;
        }
    }

    private void ShowInsertionIndicator(FrameworkElement row, bool insertAfter)
    {
        var line = row.FindName(insertAfter ? "InsertAfterLine" : "InsertBeforeLine") as System.Windows.Controls.Border;
        if (!ReferenceEquals(_activeInsertionLine, line))
        {
            ClearInsertionIndicator();
            if (line is not null)
            {
                line.Visibility = Visibility.Visible;
                _activeInsertionLine = line;
            }
        }
    }

    private void OnWidgetRowDragLeave(object sender, DragEventArgs e) => ClearInsertionIndicator();

    private bool IsValidInternalWidgetDrag(DragEventArgs e) =>
        !_isClosed
        && _viewModel.IsWidgetsSelected
        && !_viewModel.IsSearching
        && _viewModel.Widgets.CanEdit
        && _activeInternalDragWidgetId is not null
        && _activeInternalDragLayoutVersion == _viewModel.Widgets.LayoutVersion
        && e.Data.GetDataPresent(WidgetsSettingsViewModel.DragDataFormat, autoConvert: false)
        && e.Data.GetData(WidgetsSettingsViewModel.DragDataFormat, autoConvert: false) is string id
        && !string.IsNullOrWhiteSpace(id)
        && string.Equals(id, _activeInternalDragWidgetId, StringComparison.OrdinalIgnoreCase)
        && !string.Equals(id, Moxi.Core.Widgets.WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase)
        && Moxi.App.ViewModels.NotchNavigationCatalog.FindByWidgetId(id) is not null;

    private void AutoScrollDuringWidgetDrag(DragEventArgs e)
    {
        var pos = e.GetPosition(ContentScrollViewer);
        const double edgeZone = 32.0;
        if (pos.Y < edgeZone)
        {
            ContentScrollViewer.ScrollToVerticalOffset(Math.Max(0, ContentScrollViewer.VerticalOffset - 10));
        }
        else if (pos.Y > ContentScrollViewer.ActualHeight - edgeZone)
        {
            ContentScrollViewer.ScrollToVerticalOffset(ContentScrollViewer.VerticalOffset + 10);
        }
    }

    private void OnWidgetRowDragOver(object sender, DragEventArgs e)
    {
        if (IsValidInternalWidgetDrag(e)
            && sender is FrameworkElement row
            && row.DataContext is WidgetLayoutItemViewModel target
            && target.Placement is Moxi.Core.Widgets.WidgetPlacement.Primary or Moxi.Core.Widgets.WidgetPlacement.More)
        {
            var sourceId = _activeInternalDragWidgetId!;
            var sourceIsPrimary = _viewModel.Widgets.PrimaryItems.Any(i => string.Equals(i.WidgetId, sourceId, StringComparison.OrdinalIgnoreCase));
            var targetIsPrimary = target.Placement == Moxi.Core.Widgets.WidgetPlacement.Primary;
            if (targetIsPrimary && !sourceIsPrimary && _viewModel.Widgets.IsPrimaryFull)
            {
                ClearInsertionIndicator();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            if (string.Equals(sourceId, target.WidgetId, StringComparison.OrdinalIgnoreCase) || target.IsHome)
            {
                ClearInsertionIndicator();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            var insertAfter = e.GetPosition(row).Y > row.ActualHeight / 2.0;
            var targetGroup = targetIsPrimary ? _viewModel.Widgets.PrimaryItems : _viewModel.Widgets.MoreItems;
            var sourceIdx = -1;
            var targetIdx = -1;
            for (var i = 0; i < targetGroup.Count; i++)
            {
                if (string.Equals(targetGroup[i].WidgetId, sourceId, StringComparison.OrdinalIgnoreCase))
                {
                    sourceIdx = i;
                }

                if (string.Equals(targetGroup[i].WidgetId, target.WidgetId, StringComparison.OrdinalIgnoreCase))
                {
                    targetIdx = i;
                }
            }

            if (sourceIdx >= 0 && targetIdx >= 0)
            {
                var resolved = Moxi.Core.Widgets.WidgetNavigationPolicy.ResolveDropInsertionIndex(
                    sourceIdx, targetIdx, insertAfter, sameGroup: true, targetIsPrimary, sourceIsHome: false, targetGroup.Count);
                if (resolved == sourceIdx)
                {
                    ClearInsertionIndicator();
                    e.Effects = DragDropEffects.None;
                    e.Handled = true;
                    return;
                }
            }

            AutoScrollDuringWidgetDrag(e);
            ShowInsertionIndicator(row, insertAfter);
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            ClearInsertionIndicator();
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnWidgetRowDrop(object sender, DragEventArgs e)
    {
        ClearInsertionIndicator();
        if (!IsValidInternalWidgetDrag(e)
            || e.Data.GetData(WidgetsSettingsViewModel.DragDataFormat, autoConvert: false) is not string sourceId
            || sender is not FrameworkElement row
            || row.DataContext is not WidgetLayoutItemViewModel target
            || target.Placement is not (Moxi.Core.Widgets.WidgetPlacement.Primary or Moxi.Core.Widgets.WidgetPlacement.More))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        if (string.Equals(sourceId, target.WidgetId, StringComparison.OrdinalIgnoreCase))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var targetGroup = target.Placement == Moxi.Core.Widgets.WidgetPlacement.Primary
            ? _viewModel.Widgets.PrimaryItems
            : _viewModel.Widgets.MoreItems;
        var sourceIndex = -1;
        var targetIndex = -1;
        for (var i = 0; i < targetGroup.Count; i++)
        {
            if (string.Equals(targetGroup[i].WidgetId, sourceId, StringComparison.OrdinalIgnoreCase))
            {
                sourceIndex = i;
            }

            if (string.Equals(targetGroup[i].WidgetId, target.WidgetId, StringComparison.OrdinalIgnoreCase))
            {
                targetIndex = i;
            }
        }

        var sameGroup = sourceIndex >= 0;
        var insertAfter = e.GetPosition(row).Y > row.ActualHeight / 2.0;
        var resolvedIndex = targetIndex >= 0
            ? Moxi.Core.Widgets.WidgetNavigationPolicy.ResolveDropInsertionIndex(
                sourceIndex,
                targetIndex,
                insertAfter,
                sameGroup,
                targetIsPrimary: target.Placement == Moxi.Core.Widgets.WidgetPlacement.Primary,
                sourceIsHome: false,
                targetGroupCount: targetGroup.Count)
            : (int?)null;

        if (sameGroup && resolvedIndex == sourceIndex)
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var moved = _viewModel.Widgets.TryReorderOrMove(sourceId, target.Placement, resolvedIndex);
        e.Effects = moved ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWidgetGroupDragOver(object sender, DragEventArgs e)
    {
        if (IsValidInternalWidgetDrag(e) && sender is FrameworkElement { Tag: string groupTag })
        {
            var sourceId = _activeInternalDragWidgetId!;
            var sourceIsPrimary = _viewModel.Widgets.PrimaryItems.Any(i => string.Equals(i.WidgetId, sourceId, StringComparison.OrdinalIgnoreCase));
            var targetIsPrimary = string.Equals(groupTag, "Primary", StringComparison.OrdinalIgnoreCase);
            if (targetIsPrimary && !sourceIsPrimary && _viewModel.Widgets.IsPrimaryFull)
            {
                ClearInsertionIndicator();
                e.Effects = DragDropEffects.None;
                e.Handled = true;
                return;
            }

            AutoScrollDuringWidgetDrag(e);
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            ClearInsertionIndicator();
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnWidgetGroupDrop(object sender, DragEventArgs e)
    {
        ClearInsertionIndicator();
        if (!IsValidInternalWidgetDrag(e)
            || e.Data.GetData(WidgetsSettingsViewModel.DragDataFormat, autoConvert: false) is not string sourceId
            || sender is not FrameworkElement { Tag: string groupTag })
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }

        var placement = groupTag switch
        {
            "Primary" => Moxi.Core.Widgets.WidgetPlacement.Primary,
            "Hidden" => Moxi.Core.Widgets.WidgetPlacement.Hidden,
            _ => Moxi.Core.Widgets.WidgetPlacement.More,
        };
        var moved = _viewModel.Widgets.TryReorderOrMove(sourceId, placement);
        e.Effects = moved ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _navigationGeneration++;
        _widgetFocusGeneration++;
        CancelActiveWidgetDragState();
        if (_highlightClearTimer is not null)
        {
            _highlightClearTimer.Stop();
            _highlightClearTimer.Tick -= OnHighlightClearTick;
            _highlightClearTimer = null;
        }

        ClearDestinationHighlight();
        _viewModel.SearchNavigated -= OnSearchNavigated;
        _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        _viewModel.Widgets.WidgetMoved -= OnWidgetMoved;
        _viewModel.Widgets.AnnouncementRaised -= OnWidgetAnnouncementRaised;
        _viewModel.Shortcuts.AnnouncementRaised -= OnShortcutAnnouncementRaised;
        if (_viewModel.Privacy is not null)
        {
            _viewModel.Privacy.AnnouncementRaised -= OnPrivacyAnnouncementRaised;
            _viewModel.Privacy.PropertyChanged -= OnPrivacyPropertyChanged;
        }
        _viewModel.Appearance.PropertyChanged -= OnMotionPreferenceChanged;
        _viewModel.General.PropertyChanged -= OnMotionPreferenceChanged;
        Closing -= OnWindowClosing;
        SourceInitialized -= OnWindowSourceInitialized;
        if (_themeService is not null)
        {
            _themeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        }

        if (_windowService is not null)
        {
            _windowService.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _windowService.ReducedMotionChanged -= OnReducedMotionChanged;
        }

        _viewModel.Dispose();
        DataContext = null;
        _onClosedCallback(this);
    }
}
