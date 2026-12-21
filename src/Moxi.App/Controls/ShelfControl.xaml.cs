using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class ShelfControl : UserControl
{
    private Point _dragStartPoint;
    private ShelfItemViewModel? _dragCandidate;

    public ShelfControl()
    {
        InitializeComponent();
    }

    public bool IsDraggingOut { get; private set; }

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

    private void OnItemMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragCandidate is null || e.LeftButton != MouseButtonState.Pressed || DataContext is not ShelfViewModel vm)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - _dragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _dragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var paths = vm.GetDragPaths(_dragCandidate);
        _dragCandidate = null;
        if (paths.Length == 0)
        {
            return;
        }

        var data = new DataObject();
        var collection = new StringCollection();
        collection.AddRange(paths);
        data.SetFileDropList(collection);

        IsDraggingOut = true;
        try
        {
            // Exclusively Copy effect — never Move or Link.
            DragDrop.DoDragDrop(this, data, DragDropEffects.Copy);
        }
        finally
        {
            IsDraggingOut = false;
        }
    }

    private void OnItemMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        e.Handled = true;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ShelfViewModel vm)
        {
            return;
        }

        if (e.Key == Key.A && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            vm.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Delete)
        {
            // Deletes Shelf references only — NEVER deletes original files.
            vm.RemoveSelectedCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (vm.IsConfirmingClear)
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
}
