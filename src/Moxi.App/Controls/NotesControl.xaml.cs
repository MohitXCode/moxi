using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Moxi.App.ViewModels;

namespace Moxi.App.Controls;

public partial class NotesControl : UserControl
{
    private NotesViewModel? _subscribedVm;
    private Guid? _lastUndoNoteId;
    private bool _wasEditing;

    public NotesControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    public bool IsEditingNote => DataContext is NotesViewModel { IsEditing: true };

    public event EventHandler? EditorFocusRequested;

    public void FocusEditor()
    {
        EditorFocusRequested?.Invoke(this, EventArgs.Empty);
        EditorBox.Focus();
        EditorBox.CaretIndex = EditorBox.Text.Length;
    }

    /// <summary>
    /// Clears WPF's per-TextBox undo stack so Ctrl+Z cannot recover content from another or deleted note.
    /// </summary>
    internal void ResetEditorUndoHistory()
    {
        EditorBox.IsUndoEnabled = false;
        EditorBox.IsUndoEnabled = true;
    }

    /// <summary>
    /// Clears WPF's search TextBox undo stack so Ctrl+Z cannot recover cleared/reset search queries.
    /// </summary>
    internal void ResetSearchUndoHistory()
    {
        SearchBox.IsUndoEnabled = false;
        SearchBox.IsUndoEnabled = true;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(DataContext as NotesViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachViewModel();
        ResetEditorUndoHistory();
        ResetSearchUndoHistory();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        DetachViewModel();
        ResetEditorUndoHistory();
        ResetSearchUndoHistory();
        if (IsLoaded)
        {
            AttachViewModel(e.NewValue as NotesViewModel);
        }
    }

    private void AttachViewModel(NotesViewModel? vm)
    {
        if (vm is null || ReferenceEquals(_subscribedVm, vm))
        {
            return;
        }

        _subscribedVm = vm;
        _lastUndoNoteId = vm.ActiveNoteId;
        _wasEditing = vm.IsEditing;
        vm.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void DetachViewModel()
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedVm = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not NotesViewModel vm)
        {
            return;
        }

        if (e.PropertyName == nameof(NotesViewModel.ActiveNoteId))
        {
            if (_lastUndoNoteId != vm.ActiveNoteId)
            {
                _lastUndoNoteId = vm.ActiveNoteId;
                ResetEditorUndoHistory();
            }
        }
        else if (e.PropertyName == nameof(NotesViewModel.IsEditing))
        {
            if (_wasEditing && !vm.IsEditing)
            {
                ResetEditorUndoHistory();
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
                {
                    if (!vm.IsEditing && IsVisible)
                    {
                        RestoreListFocus(vm);
                    }
                });
            }
            else if (!_wasEditing && vm.IsEditing)
            {
                ResetEditorUndoHistory();
            }

            _wasEditing = vm.IsEditing;
        }
        else if (e.PropertyName == nameof(NotesViewModel.EditorText) && string.IsNullOrEmpty(vm.EditorText) && !vm.IsEditing)
        {
            // Ensure undo stack is cleared if notes are deleted/reset while editor is inactive.
            ResetEditorUndoHistory();
        }
        else if (e.PropertyName == nameof(NotesViewModel.SearchQuery) && string.IsNullOrEmpty(vm.SearchQuery) && !SearchBox.IsKeyboardFocused)
        {
            // Ensure Ctrl+Z cannot recover a search query cleared by ClearSearch or DeleteAllNotesAsync.
            ResetSearchUndoHistory();
        }
    }

    private void RestoreListFocus(NotesViewModel vm)
    {
        if (vm.SelectedIndex >= 0 && vm.SelectedIndex < NotesListControl.Items.Count)
        {
            NotesListControl.ScrollIntoView(NotesListControl.Items[vm.SelectedIndex]);
            if (NotesListControl.ItemContainerGenerator.ContainerFromIndex(vm.SelectedIndex) is ListBoxItem item && item.Focusable)
            {
                item.Focus();
                return;
            }
        }

        if (NewNoteButton.IsVisible && NewNoteButton.IsEnabled)
        {
            NewNoteButton.Focus();
        }
    }

    private void OnNoteRowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: NoteListItemViewModel item } && DataContext is NotesViewModel vm)
        {
            _ = vm.OpenNoteCommand.ExecuteAsync(item);
            e.Handled = true;
        }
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
        if (DataContext is not NotesViewModel vm || e.Key == Key.ImeProcessed)
        {
            return;
        }

        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            switch (e.Key)
            {
                case Key.N:
                    if (!vm.IsConfirmingDelete)
                    {
                        _ = vm.CreateNoteCommand.ExecuteAsync(null);
                        e.Handled = true;
                    }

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

        var sv = FindVisualChild<ScrollViewer>(NotesListControl);
        if (vm.SelectedIndex == 0 && sv is not null)
        {
            sv.ScrollToTop();
            return;
        }

        if (vm.SelectedIndex == NotesListControl.Items.Count - 1 && sv is not null)
        {
            sv.ScrollToBottom();
            return;
        }

        NotesListControl.ScrollIntoView(NotesListControl.Items[vm.SelectedIndex]);
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
