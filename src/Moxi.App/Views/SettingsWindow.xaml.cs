using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Moxi.App.Services;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Behavior;
using Moxi.Core.Motion;
using Moxi.Core.Platform;
using Moxi.Platform.Windows;

namespace Moxi.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private readonly Action<SettingsWindow> _onClosedCallback;
    private readonly ThemeService? _themeService;
    private readonly IPlatformWindowService? _windowService;
    private bool _allowClose;
    private bool _isFlushingOnClose;
    private bool _isClamping;
    private bool _isClosed;
    private Point? _widgetDragStart;
    private string? _draggingWidgetId;
    private string? _activeInternalDragWidgetId;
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
        SourceInitialized += OnWindowSourceInitialized;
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
            if (SearchBox.IsKeyboardFocusWithin)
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
                    e.Handled = true;
                    return;
                }

                var vk = (uint)KeyInterop.VirtualKeyFromKey(key);
                if (Moxi.Core.Shortcuts.ShortcutValidator.IsModifierVirtualKey(vk))
                {
                    e.Handled = true;
                    return;
                }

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

                var gesture = new Moxi.Core.Shortcuts.ShortcutGesture(mods, vk);
                _ = _viewModel.Shortcuts.ApplyRecordedGestureAsync(recordingAction, gesture);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape && _viewModel.IsSearching)
        {
            _viewModel.SearchText = string.Empty;
            e.Handled = true;
        }
    }

    private void OnSearchBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _viewModel.SelectFirstSearchResult();
            e.Handled = true;
        }
    }

    private async void OnWindowClosing(object? sender, CancelEventArgs e)
    {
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
            try
            {
                _ = DragDrop.DoDragDrop(source, data, DragDropEffects.Move);
            }
            finally
            {
                ClearInsertionIndicator();
                _activeInternalDragWidgetId = null;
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
        _viewModel.Widgets.CanEdit
        && _activeInternalDragWidgetId is not null
        && e.Data.GetDataPresent(WidgetsSettingsViewModel.DragDataFormat)
        && e.Data.GetData(WidgetsSettingsViewModel.DragDataFormat) is string id
        && string.Equals(id, _activeInternalDragWidgetId, StringComparison.OrdinalIgnoreCase);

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
            && row.DataContext is WidgetLayoutItemViewModel target)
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
            || e.Data.GetData(WidgetsSettingsViewModel.DragDataFormat) is not string sourceId
            || sender is not FrameworkElement row
            || row.DataContext is not WidgetLayoutItemViewModel target)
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
            e.Effects = DragDropEffects.None;
        }

        e.Handled = true;
    }

    private void OnWidgetGroupDrop(object sender, DragEventArgs e)
    {
        if (!IsValidInternalWidgetDrag(e)
            || e.Data.GetData(WidgetsSettingsViewModel.DragDataFormat) is not string sourceId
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
