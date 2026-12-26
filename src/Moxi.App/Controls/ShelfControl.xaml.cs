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
    private bool _isDraggingOut;
    private bool _isValidatingDrag;

    public ShelfControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;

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
        CancelPendingDrag();
        DetachVm();
    }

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
        var idx = ShelfList.Items.IndexOf(selected);
        if (idx < 0 || FindScrollViewer(ShelfList) is not { } sv)
        {
            ShelfList.ScrollIntoView(selected);
            return;
        }

        if (sv.ScrollableHeight <= 0 || sv.ViewportHeight <= 0)
        {
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
            {
                if (_subscribedVm?.SelectedItem is { } current && ShelfList.IsVisible)
                {
                    ScrollSelectedItemIntoViewCore(current);
                }
            });
            return;
        }

        ScrollSelectedItemIntoViewCore(selected);
    }

    private void ScrollSelectedItemIntoViewCore(ShelfItemViewModel selected)
    {
        var idx = ShelfList.Items.IndexOf(selected);
        if (idx < 0)
        {
            return;
        }

        if (FindScrollViewer(ShelfList) is { ScrollableHeight: > 0 } sv)
        {
            if (idx < sv.VerticalOffset)
            {
                sv.ScrollToVerticalOffset(idx);
                sv.UpdateLayout();
            }
            else if (sv.ViewportHeight > 0 && idx >= sv.VerticalOffset + sv.ViewportHeight)
            {
                sv.ScrollToVerticalOffset(Math.Min(sv.ScrollableHeight, idx - sv.ViewportHeight + 1));
                sv.UpdateLayout();
            }

            return;
        }

        ShelfList.ScrollIntoView(selected);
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
    }

    private async void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || _isValidatingDrag || _isDraggingOut || e.LeftButton != MouseButtonState.Pressed || DataContext is not ShelfViewModel vm)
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
        var candidatePaths = vm.GetCandidateDragPaths(candidate);
        if (candidatePaths.Length == 0)
        {
            return;
        }

        CancelPendingDrag();
        using var cts = new CancellationTokenSource();
        _pendingDragCts = cts;
        _isValidatingDrag = true;

        string[] paths;
        try
        {
            paths = await vm.ValidateDragPathsAsync(candidatePaths, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            _isValidatingDrag = false;
            if (ReferenceEquals(_pendingDragCts, cts))
            {
                _pendingDragCts = null;
            }
        }

        // Never start a late drag if the gesture was cancelled or the button was released during validation.
        if (cts.IsCancellationRequested || Mouse.LeftButton != MouseButtonState.Pressed || !IsLoaded || paths.Length == 0)
        {
            return;
        }

        var data = new DataObject();
        var collection = new StringCollection();
        collection.AddRange(paths);
        data.SetFileDropList(collection);

        _isDraggingOut = true;
        try
        {
            // Exclusively Copy effect — never Move or Link.
            DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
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

    private void CancelPendingDrag()
    {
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

        if (e.Key == Key.A && hasCtrl)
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
