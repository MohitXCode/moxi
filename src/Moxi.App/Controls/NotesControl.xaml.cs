using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class NotesControl : UserControl
{
    public NotesControl()
    {
        InitializeComponent();
    }

    public bool IsEditingNote => DataContext is NotesViewModel { IsEditing: true };

    public event EventHandler? EditorFocusRequested;

    public void FocusEditor()
    {
        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
        EditorBox.CaretIndex = EditorBox.Text.Length;
    }

    private void OnActionClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
    }

    private void OnControlMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
    }

    private void OnEditorGotFocus(object sender, RoutedEventArgs e)
    {
        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not NotesViewModel vm)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            switch (e.Key)
            {
                case Key.N:
                    _ = vm.CreateNoteCommand.ExecuteAsync(null);
                    e.Handled = true;
                    break;
                case Key.S:
                    _ = vm.SaveNowCommand.ExecuteAsync(null);
                    e.Handled = true;
                    break;
                case Key.F:
                    if (!vm.IsEditing)
                    {
                        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
                        SearchBox.Focus();
                        SearchBox.SelectAll();
                        e.Handled = true;
                    }

                    break;
            }
        }
        else if (e.Key == Key.Down && !vm.IsEditing && !vm.IsConfirmingDelete)
        {
            vm.MoveSelection(1);
            ScrollSelectedIntoView(vm);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && !vm.IsEditing && !vm.IsConfirmingDelete)
        {
            vm.MoveSelection(-1);
            ScrollSelectedIntoView(vm);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter
            && !vm.IsEditing
            && !vm.IsConfirmingDelete
            && vm.SelectedIndex >= 0
            && Keyboard.FocusedElement is not System.Windows.Controls.Primitives.ButtonBase)
        {
            _ = vm.OpenSelectedNoteAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (vm.IsConfirmingDelete)
            {
                vm.CancelDeleteCommand.Execute(null);
                e.Handled = true;
            }
            else if (vm.IsEditing)
            {
                _ = vm.BackToListCommand.ExecuteAsync(null);
                e.Handled = true;
            }
            else if (!string.IsNullOrEmpty(vm.SearchQuery))
            {
                vm.SearchQuery = string.Empty;
                e.Handled = true;
            }
        }
    }

    private void ScrollSelectedIntoView(NotesViewModel vm)
    {
        if (vm.SelectedIndex < 0 || vm.SelectedIndex >= NotesListControl.Items.Count)
        {
            return;
        }

        if (NotesListControl.ItemContainerGenerator.ContainerFromIndex(vm.SelectedIndex) is FrameworkElement el)
        {
            el.BringIntoView();
        }
    }
}
