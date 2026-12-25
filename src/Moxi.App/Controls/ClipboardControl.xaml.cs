using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class ClipboardControl : UserControl
{
    private ClipboardViewModel? _subscribedVm;

    public ClipboardControl()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Unloaded += OnUnloaded;
        ConfirmClearButton.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => CancelClearButton.Focus());
            }
        };
        ConfirmDisableButton.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true)
            {
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => CancelDisableButton.Focus());
            }
        };
    }

    public event EventHandler? CloseRequested;

    public event EventHandler? SearchFocusRequested;

    public bool IsInteracting =>
        SearchBox.IsKeyboardFocusWithin
        || ClipboardOverflowMenu.IsOpen
        || (DataContext is ClipboardViewModel { IsConfirmingClear: true } or ClipboardViewModel { IsConfirmingDisable: true });

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is ClipboardViewModel { IsEnabled: true } vm)
        {
            vm.RefreshRelativeTimes();
        }
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachVm();
        if (e.NewValue is ClipboardViewModel vm)
        {
            _subscribedVm = vm;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.HistoryClearedOrDisabled += OnHistoryClearedOrDisabled;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => DetachVm();

    private void DetachVm()
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm.HistoryClearedOrDisabled -= OnHistoryClearedOrDisabled;
            _subscribedVm = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ClipboardViewModel.SelectedEntry)
            && _subscribedVm?.SelectedEntry is { } selected
            && EntriesList.IsVisible)
        {
            EntriesList.ScrollIntoView(selected);
        }
    }

    private void OnHistoryClearedOrDisabled(object? sender, EventArgs e)
    {
        SearchBox.Clear();
        SearchBox.IsUndoEnabled = false;
        SearchBox.IsUndoEnabled = true;
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnClearSearchClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => SearchBox.Focus());
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        ClipboardOverflowMenu.PlacementTarget = ClipboardMoreButton;
        ClipboardOverflowMenu.IsOpen = true;
    }

    private void OnOverflowMenuClosed(object sender, RoutedEventArgs e)
    {
        if (ClipboardMoreButton.IsVisible)
        {
            ClipboardMoreButton.Focus();
        }
    }

    private void OnCancelClearClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => ClipboardMoreButton.Focus());
    }

    private void OnCancelDisableClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () => ClipboardMoreButton.Focus());
    }

    private void OnNotNowClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // Keep clicks inside the clipboard panel from collapsing the notch.
        e.Handled = true;
    }

    private void OnEntryRowClick(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (sender is FrameworkElement { DataContext: ClipboardEntryItem item }
            && DataContext is ClipboardViewModel vm)
        {
            vm.SelectedEntry = item;
            vm.CopyEntryCommand.Execute(item);
        }
    }

    private void OnSearchGotFocus(object sender, RoutedEventArgs e)
    {
        SearchFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ClipboardViewModel vm)
        {
            return;
        }

        if (e.Key == Key.F
            && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
            && vm.IsEnabled
            && !ClipboardOverflowMenu.IsOpen
            && !vm.IsConfirmingClear
            && !vm.IsConfirmingDisable)
        {
            SearchBox.Focus();
            Keyboard.Focus(SearchBox);
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (ClipboardOverflowMenu.IsOpen)
            {
                ClipboardOverflowMenu.IsOpen = false;
                e.Handled = true;
            }
            else if (vm.IsConfirmingDisable)
            {
                vm.CancelDisableCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsConfirmingClear)
            {
                vm.CancelClearCommand.Execute(null);
                e.Handled = true;
            }
            else if (!string.IsNullOrEmpty(vm.SearchQuery))
            {
                vm.SearchQuery = string.Empty;
                e.Handled = true;
            }

            return;
        }

        // Do not intercept keys while a confirmation/menu is active or when a button holds focus.
        if (!vm.IsEnabled
            || ClipboardOverflowMenu.IsOpen
            || vm.IsConfirmingClear
            || vm.IsConfirmingDisable
            || Keyboard.FocusedElement is System.Windows.Controls.Primitives.ButtonBase)
        {
            return;
        }

        if (e.Key == Key.Down)
        {
            vm.MoveSelection(1);
            e.Handled = true;
        }
        else if (e.Key == Key.Up)
        {
            vm.MoveSelection(-1);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            vm.CopyEntryCommand.Execute(vm.SelectedEntry);
            e.Handled = true;
        }
    }
}
