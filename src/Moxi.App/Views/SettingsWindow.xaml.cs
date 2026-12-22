using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Moxi.App.Services;
using Moxi.App.ViewModels.Settings;

namespace Moxi.App.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsViewModel _viewModel;
    private readonly Action<SettingsWindow> _onClosedCallback;
    private readonly ThemeService? _themeService;
    private bool _allowClose;
    private bool _isFlushingOnClose;

    public SettingsWindow(SettingsViewModel viewModel, Action<SettingsWindow> onClosedCallback, ThemeService? themeService = null)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(onClosedCallback);

        _viewModel = viewModel;
        _onClosedCallback = onClosedCallback;
        _themeService = themeService;

        InitializeComponent();
        DataContext = _viewModel;
        Closing += OnWindowClosing;
        SourceInitialized += OnWindowSourceInitialized;
        if (_themeService is not null)
        {
            _themeService.EffectiveThemeChanged += OnEffectiveThemeChanged;
        }
    }

    public SettingsViewModel ViewModel => _viewModel;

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
                    _viewModel.DiscardPendingChanges();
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

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Closing -= OnWindowClosing;
        SourceInitialized -= OnWindowSourceInitialized;
        if (_themeService is not null)
        {
            _themeService.EffectiveThemeChanged -= OnEffectiveThemeChanged;
        }

        _viewModel.Dispose();
        DataContext = null;
        _onClosedCallback(this);
    }
}
