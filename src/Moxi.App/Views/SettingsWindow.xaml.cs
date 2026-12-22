using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Moxi.App.ViewModels.Settings;

namespace Moxi.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private readonly Action<SettingsWindow> _onClosedCallback;
    private bool _allowClose;
    private bool _isFlushingOnClose;

    public SettingsWindow(SettingsViewModel viewModel, Action<SettingsWindow> onClosedCallback)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(onClosedCallback);

        _viewModel = viewModel;
        _onClosedCallback = onClosedCallback;

        InitializeComponent();
        DataContext = _viewModel;
        Closing += OnWindowClosing;
    }

    public SettingsViewModel ViewModel => _viewModel;

    public void ForceCloseWithoutPrompt()
    {
        _allowClose = true;
        Close();
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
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

        if (!_viewModel.General.HasPendingChanges && !_viewModel.General.HasSaveError)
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
                    _viewModel.General.DiscardPendingChanges();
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

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Closing -= OnWindowClosing;
        _viewModel.Dispose();
        DataContext = null;
        _onClosedCallback(this);
    }
}
