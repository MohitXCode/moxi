using System.Windows;
using Moxi.App.ViewModels;
using Moxi.App.ViewModels.Settings;
using Moxi.App.Views;
using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Platform;
using Moxi.Core.Shortcuts;

namespace Moxi.App.Services;

/// <summary>
/// Lazily manages the single-instance standalone <see cref="SettingsWindow"/>.
/// Does not retain closed window references and never terminates Moxi when closed.
/// </summary>
public sealed class SettingsWindowService : IDisposable
{
    private readonly MoxiSettingsService _settingsService;
    private readonly ThemeService? _themeService;
    private readonly ClipboardViewModel? _clipboardViewModel;
    private readonly IStartupService? _startupService;
    private readonly IPlatformWindowService? _windowService;
    private readonly IShortcutRegistrationService? _shortcutService;
    private readonly DataManagementService? _dataManagementService;
    private SettingsWindow? _currentWindow;
    private bool _disposed;

    public SettingsWindowService(
        MoxiSettingsService settingsService,
        ThemeService? themeService = null,
        ClipboardViewModel? clipboardViewModel = null,
        IStartupService? startupService = null,
        IPlatformWindowService? windowService = null,
        IShortcutRegistrationService? shortcutService = null,
        DataManagementService? dataManagementService = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _themeService = themeService;
        _clipboardViewModel = clipboardViewModel;
        _startupService = startupService;
        _windowService = windowService;
        _shortcutService = shortcutService;
        _dataManagementService = dataManagementService;
    }

    public bool IsOpen => _currentWindow is not null;

    public SettingsWindow Show(SettingsSectionId section = SettingsSectionId.General)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (_currentWindow is { } existing)
        {
            existing.ViewModel.SelectedSection = section;
            existing.ViewModel.SearchText = string.Empty;
            if (existing.WindowState == WindowState.Minimized)
            {
                existing.WindowState = WindowState.Normal;
            }

            existing.Activate();
            return existing;
        }

        var vm = new SettingsViewModel(
            _settingsService,
            clipboardViewModel: _clipboardViewModel,
            startupService: _startupService,
            windowService: _windowService,
            shortcutRegistrationService: _shortcutService,
            dataManagementService: _dataManagementService)
        {
            SelectedSection = section,
        };
        var window = new SettingsWindow(vm, OnWindowClosed, _themeService, _windowService);
        _currentWindow = window;
        window.Show();
        window.Activate();
        return window;
    }

    public bool HasPendingChanges =>
        _currentWindow is { } window && window.ViewModel.HasPendingChanges;

    public bool IsRecordingShortcut =>
        _currentWindow is { } window && window.ViewModel.Shortcuts.IsRecording;

    public Task<bool> FlushPendingAsync() =>
        _currentWindow is { } window ? window.ViewModel.FlushPendingAsync() : Task.FromResult(true);

    public SettingsReconciliationResult DiscardPendingChanges() =>
        _currentWindow is { } window ? window.ViewModel.DiscardPendingChanges() : SettingsReconciliationResult.Ok;

    public Task<SettingsReconciliationResult> DiscardPendingChangesAsync() =>
        _currentWindow is { } window ? window.ViewModel.DiscardPendingChangesAsync() : Task.FromResult(SettingsReconciliationResult.Ok);

    public void AcknowledgeRollbackFailure() => _currentWindow?.ViewModel.AcknowledgeRollbackFailure();

    public void CloseIfOpen()
    {
        if (_currentWindow is { } window)
        {
            window.ForceCloseWithoutPrompt();
        }
    }

    private void OnWindowClosed(SettingsWindow closed)
    {
        if (ReferenceEquals(_currentWindow, closed))
        {
            _currentWindow = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CloseIfOpen();
    }
}
