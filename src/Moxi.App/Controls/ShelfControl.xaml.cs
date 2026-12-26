using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class ShelfControl : UserControl
{
    private Point _dragStartPoint;
    private ShelfItemViewModel? _dragCandidate;
    private CancellationTokenSource? _pendingDragCts;
    private ShelfViewModel? _subscribedVm;
    private Window? _subscribedWindow;
    private IDisposable? _windowDeactivatedSubscription;
    private ScrollViewer? _cachedScrollViewer;
    private long _dragGestureGeneration;
    private bool _isDraggingOut;
    private bool _isValidatingDrag;

    internal Func<DependencyObject, DataObject, DragDropEffects, DragDropEffects> DragDropLauncher { get; set; } =
        DragDrop.DoDragDrop;

    internal Func<bool> IsLeftMousePressed { get; set; } =
        static () => Mouse.LeftButton == MouseButtonState.Pressed;

    internal Func<Window, EventHandler, IDisposable> SubscribeWindowDeactivated { get; set; } =
        static (window, handler) => new WindowDeactivatedSubscription(window, handler);

    public ShelfControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnControlIsVisibleChanged;

        ConfirmClearButton.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => CancelClearButton.Focus());
            }
        };
    }

    public bool IsDraggingOut => _isDraggingOut || _isValidatingDrag;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachWindow(Window.GetWindow(this));
        AttachVm(DataContext as ShelfViewModel);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        CancelPendingDrag();
        DetachVm();
        if (IsLoaded)
        {
            AttachVm(e.NewValue as ShelfViewModel);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _cachedScrollViewer = null;
        CancelPendingDrag();
        DetachWindow();
        DetachVm();
    }

    private void OnControlIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            CancelPendingDrag();
        }
    }

    private void AttachWindow(Window? window)
    {
        if (ReferenceEquals(_subscribedWindow, window))
        {
            return;
        }

        DetachWindow();
        _subscribedWindow = window;
        if (_subscribedWindow is not null)
        {
            _windowDeactivatedSubscription = SubscribeWindowDeactivated(_subscribedWindow, OnHostWindowDeactivated);
        }
    }

    private void DetachWindow()
    {
        _windowDeactivatedSubscription?.Dispose();
        _windowDeactivatedSubscription = null;
        _subscribedWindow = null;
    }

    private sealed class WindowDeactivatedSubscription : IDisposable
    {
        private Window? _window;
        private EventHandler? _handler;

        public WindowDeactivatedSubscription(Window window, EventHandler handler)
        {
            _window = window;
            _handler = handler;
            window.Deactivated += handler;
        }

        public void Dispose()
        {
            if (_window is not null && _handler is not null)
            {
                _window.Deactivated -= _handler;
                _window = null;
                _handler = null;
            }
        }
    }

    private void OnHostWindowDeactivated(object? sender, EventArgs e) => CancelPendingDrag();

    private void AttachVm(ShelfViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_subscribedVm, vm))
        {
            return;
        }

        DetachVm();
        _subscribedVm = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        vm.ShelfClearedOrEmptied += OnShelfClearedOrEmptied;
    }

    private void DetachVm()
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm.ShelfClearedOrEmptied -= OnShelfClearedOrEmptied;
            _subscribedVm = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShelfViewModel.SelectedItem)
            && _subscribedVm?.SelectedItem is { } selected
            && ShelfList.IsVisible)
        {
            ScrollSelectedItemIntoView(selected);
        }
        else if (e.PropertyName == nameof(ShelfViewModel.IsConfirmingClear)
            && _subscribedVm is { IsConfirmingClear: false, HasItems: true }
            && IsKeyboardFocusWithin)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => ClearShelfButton.Focus());
        }
    }

    private void OnShelfClearedOrEmptied(object? sender, EventArgs e)
    {
        if (IsLoaded && EmptyAddFilesButton.IsVisible)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => EmptyAddFilesButton.Focus());
        }
    }

    private void ScrollSelectedItemIntoView(ShelfItemViewModel selected)
    {
        if (ShelfList.ItemContainerGenerator.ContainerFromItem(selected) is FrameworkElement container)
        {
            container.BringIntoView();
            return;
        }

        _cachedScrollViewer ??= FindScrollViewer(ShelfList);
        if (_cachedScrollViewer is { ScrollableHeight: > 0, ViewportHeight: > 0 })
        {
            ShelfList.ScrollIntoView(selected);
            return;
        }

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (_subscribedVm?.SelectedItem is { } current && ShelfList.IsVisible)
            {
                if (ShelfList.ItemContainerGenerator.ContainerFromItem(current) is FrameworkElement loadedContainer)
                {
                    loadedContainer.BringIntoView();
                }
                else
                {
                    ShelfList.ScrollIntoView(current);
                }
            }
        });
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv)
            {
                return sv;
            }

            var nested = FindScrollViewer(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private async void OnAddFilesClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (DataContext is not ShelfViewModel vm)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Title = "Add files to Moxi Shelf",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog() == true && dialog.FileNames.Length > 0)
        {
            await vm.AddPathsAsync(dialog.FileNames);
        }
    }

    private void OnItemMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) is not null)
        {
            return;
        }

        if (sender is not FrameworkElement { DataContext: ShelfItemViewModel item } || DataContext is not ShelfViewModel vm)
        {
            return;
        }

        // Invalidate any earlier pending validation before starting a new gesture.
        CancelPendingDrag();
        _dragStartPoint = e.GetPosition(this);
        _dragCandidate = item;

        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            vm.SelectRange(item);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            vm.ToggleSelect(item);
        }
        else if (!item.IsSelected)
        {
            vm.SelectSingle(item);
        }

        if (sender is DependencyObject dep)
        {
            FindAncestor<ListBoxItem>(dep)?.Focus();
        }
        e.Handled = true;
    }

    private async void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || _isValidatingDrag || _isDraggingOut || !IsLeftMousePressed() || DataContext is not ShelfViewModel vm)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var candidate = _dragCandidate;
        _dragCandidate = null;
        await StartValidatedOutgoingDragAsync(candidate, vm);
    }

    internal async Task<bool> StartValidatedOutgoingDragAsync(ShelfItemViewModel candidate, ShelfViewModel vm)
    {
        var request = vm.CreateDragRequest(candidate);
        if (request.Candidates.Length == 0)
        {
            return false;
        }

        CancelPendingDrag();
        var gestureGeneration = Volatile.Read(ref _dragGestureGeneration);
        using var cts = new CancellationTokenSource();
        _pendingDragCts = cts;
        _isValidatingDrag = true;

        string[] paths;
        try
        {
            paths = await vm.ValidateDragPathsAsync(request, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _isValidatingDrag = false;
            if (ReferenceEquals(_pendingDragCts, cts))
            {
                _pendingDragCts = null;
            }
        }

        // Re-verify ownership, lifecycle, pointer state, and in-memory entry eligibility before DoDragDrop.
        if (cts.IsCancellationRequested
            || gestureGeneration != Volatile.Read(ref _dragGestureGeneration)
            || !ReferenceEquals(DataContext, vm)
            || !IsLeftMousePressed()
            || !IsLoaded
            || !IsVisible)
        {
            return false;
        }

        paths = vm.FilterStillEligiblePaths(request, paths);
        if (paths.Length == 0)
        {
            return false;
        }

        var data = new DataObject();
        var collection = new StringCollection();
        collection.AddRange(paths);
        data.SetFileDropList(collection);

        _isDraggingOut = true;
        try
        {
            // Exclusively Copy effect — never Move or Link.
            DragDropLauncher(this, data, DragDropEffects.Copy);
            return true;
        }
        finally
        {
            _isDraggingOut = false;
        }
    }

    private void OnItemMouseUp(object sender, MouseButtonEventArgs e)
    {
        CancelPendingDrag();
        e.Handled = true;
    }

    internal void CancelPendingDrag()
    {
        Interlocked.Increment(ref _dragGestureGeneration);
        _dragCandidate = null;
        var cts = Interlocked.Exchange(ref _pendingDragCts, null);
        if (cts is not null)
        {
            cts.Cancel();
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ShelfViewModel vm)
        {
            return;
        }

        var extendRange = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var hasCtrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

        if (e.Key == Key.A && hasCtrl && !vm.IsConfirmingClear && vm.HasItems)
        {
            vm.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && !vm.IsConfirmingClear && vm.HasItems)
        {
            vm.MoveSelection(1, extendRange);
            FocusSelectedListBoxItem();
            e.Handled = true;
        }
        else if (e.Key == Key.Up && !vm.IsConfirmingClear && vm.HasItems)
        {
            vm.MoveSelection(-1, extendRange);
            FocusSelectedListBoxItem();
            e.Handled = true;
        }
        else if (e.Key == Key.Home && !vm.IsConfirmingClear && vm.HasItems)
        {
            vm.MoveSelectionToBoundary(toEnd: false, extendRange);
            FocusSelectedListBoxItem();
            e.Handled = true;
        }
        else if (e.Key == Key.End && !vm.IsConfirmingClear && vm.HasItems)
        {
            vm.MoveSelectionToBoundary(toEnd: true, extendRange);
            FocusSelectedListBoxItem();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete && !vm.IsConfirmingClear)
        {
            // Deletes Shelf references only — NEVER deletes original files.
            vm.RemoveSelectedCommand.Execute(null);
            if (vm.HasItems)
            {
                FocusSelectedListBoxItem();
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (_isValidatingDrag || _pendingDragCts is not null)
            {
                CancelPendingDrag();
                e.Handled = true;
            }
            else if (vm.IsConfirmingClear)
            {
                vm.CancelClearCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.Items.Any(static i => i.IsSelected))
            {
                vm.ClearSelection();
                e.Handled = true;
            }
        }
    }

    private void FocusSelectedListBoxItem()
    {
        if (_subscribedVm?.SelectedItem is not { } selected)
        {
            return;
        }

        if (ShelfList.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem container)
        {
            container.Focus();
        }
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        var node = current;
        while (node is not null)
        {
            if (node is T match)
            {
                return match;
            }

            node = System.Windows.Media.VisualTreeHelper.GetParent(node);
        }

        return null;
    }
}
