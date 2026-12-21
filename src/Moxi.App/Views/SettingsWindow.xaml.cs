using System.Windows;
using System.Windows.Input;
using Moxi.App.ViewModels.Settings;

namespace Moxi.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private readonly Action<SettingsWindow> _onClosedCallback;

    public SettingsWindow(SettingsViewModel viewModel, Action<SettingsWindow> onClosedCallback)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(onClosedCallback);

        _viewModel = viewModel;
        _onClosedCallback = onClosedCallback;

        InitializeComponent();
        DataContext = _viewModel;
    }

    public SettingsViewModel ViewModel => _viewModel;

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

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _ = _viewModel.FlushPendingAsync();
        _viewModel.Dispose();
        DataContext = null;
        _onClosedCallback(this);
    }
}
