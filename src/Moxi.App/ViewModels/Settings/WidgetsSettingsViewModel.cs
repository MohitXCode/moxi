using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;
using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels.Settings;

public sealed record DefaultWidgetOption(string WidgetId, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Manages customizable widget navigation layout, visibility, default opening widget,
/// automatic media switching, and transactional reset bound to <see cref="MoxiSettingsService"/>.
/// </summary>
public sealed partial class WidgetsSettingsViewModel : ObservableObject, IDisposable
{
    public const string DragDataFormat = "Moxi.WidgetLayoutItemId";

    private readonly MoxiSettingsService _settingsService;
    private readonly ClipboardViewModel? _clipboardViewModel;
    private readonly Action<Action> _uiDispatch;
    private readonly object _stateSync = new();

    private WidgetLayoutSettings _layout = new();
    private WidgetLayoutSettings? _pendingLayout;
    private bool _pendingReset;
    private long _changeSeq;
    private long _layoutRev;
    private long _resetRev;
    private Task _activeWrites = Task.CompletedTask;
    private bool _applying;
    private bool _disposed;

    [ObservableProperty]
    private bool _autoShowActiveMedia = true;

    [ObservableProperty]
    private string _defaultWidgetId = WidgetLayoutSettings.AutomaticDefaultWidget;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string? _saveError;

    [ObservableProperty]
    private string? _recoveryMessage;

    [ObservableProperty]
    private bool _isReadOnly;

    [ObservableProperty]
    private bool _isResetConfirmationVisible;

    [ObservableProperty]
    private bool _isClipboardEraseConfirmVisible;

    public WidgetsSettingsViewModel(
        MoxiSettingsService settingsService,
        Action<Action>? uiDispatch = null,
        ClipboardViewModel? clipboardViewModel = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _clipboardViewModel = clipboardViewModel;
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

        ApplySnapshot(_settingsService.Current.Widgets);
        ApplyLoadState(_settingsService.LoadState);
        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
        if (_clipboardViewModel is not null)
        {
            _clipboardViewModel.PropertyChanged += OnClipboardViewModelPropertyChanged;
        }
    }

    public ObservableCollection<WidgetLayoutItemViewModel> PrimaryItems { get; } = [];

    public ObservableCollection<WidgetLayoutItemViewModel> MoreItems { get; } = [];

    public ObservableCollection<WidgetLayoutItemViewModel> HiddenItems { get; } = [];

    public ObservableCollection<DefaultWidgetOption> DefaultWidgetOptions { get; } = [];

    public bool HasMoreItems => MoreItems.Count > 0;

    public bool HasHiddenItems => HiddenItems.Count > 0;

    public bool HasStatusMessage => !string.IsNullOrEmpty(StatusMessage);

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasRecoveryBanner => !string.IsNullOrEmpty(RecoveryMessage);

    public bool CanEdit => !IsReadOnly;

    public string PrimaryCapacityText => $"{PrimaryItems.Count} / {WidgetLayoutSettings.MaxPrimaryWidgets}";

    public bool IsPrimaryFull => PrimaryItems.Count >= WidgetLayoutSettings.MaxPrimaryWidgets;

    public bool IsClipboardHidden =>
        _clipboardViewModel is not null
        && WidgetLayoutValidator.GetPlacement(_layout, WidgetLayoutSettings.ClipboardWidgetId) == WidgetPlacement.Hidden;

    public string ClipboardMonitoringStatus => _clipboardViewModel switch
    {
        null => "Unavailable",
        { IsEnabled: false } => "Disabled",
        { IsPaused: true } => "Paused",
        _ => "Active",
    };

    public bool CanPauseClipboard => _clipboardViewModel is { IsEnabled: true, IsPaused: false };

    public bool CanResumeClipboard => _clipboardViewModel is { IsEnabled: true, IsPaused: true };

    public bool CanDisableClipboard => _clipboardViewModel is { IsEnabled: true };

    [RelayCommand]
    private void PauseClipboard() => _clipboardViewModel?.TogglePauseCommand.Execute(null);

    [RelayCommand]
    private void ResumeClipboard() => _clipboardViewModel?.TogglePauseCommand.Execute(null);

    [RelayCommand]
    private void RequestDisableClipboard() => IsClipboardEraseConfirmVisible = true;

    [RelayCommand]
    private void CancelDisableClipboard() => IsClipboardEraseConfirmVisible = false;

    [RelayCommand]
    private void ConfirmDisableClipboard()
    {
        IsClipboardEraseConfirmVisible = false;
        if (_clipboardViewModel is null)
        {
            return;
        }

        _clipboardViewModel.DisableAndEraseCommand.Execute(null);
        NotifyClipboardStateChanged();
    }

    private void OnClipboardViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ClipboardViewModel.IsEnabled) or nameof(ClipboardViewModel.IsPaused))
        {
            NotifyClipboardStateChanged();
        }
    }

    private void NotifyClipboardStateChanged()
    {
        OnPropertyChanged(nameof(IsClipboardHidden));
        OnPropertyChanged(nameof(ClipboardMonitoringStatus));
        OnPropertyChanged(nameof(CanPauseClipboard));
        OnPropertyChanged(nameof(CanResumeClipboard));
        OnPropertyChanged(nameof(CanDisableClipboard));
    }

    public bool HasPendingChanges
    {
        get
        {
            lock (_stateSync)
            {
                return _pendingLayout is not null || _pendingReset || !_activeWrites.IsCompleted;
            }
        }
    }

    partial void OnStatusMessageChanged(string? value) => OnPropertyChanged(nameof(HasStatusMessage));

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnRecoveryMessageChanged(string? value) => OnPropertyChanged(nameof(HasRecoveryBanner));

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    partial void OnAutoShowActiveMediaChanged(bool value)
    {
        if (!_applying)
        {
            QueueLayoutUpdate(_layout with { AutoShowActiveMedia = value });
        }
    }

    partial void OnDefaultWidgetIdChanged(string value)
    {
        if (!_applying)
        {
            var normalized = WidgetLayoutValidator.Normalize(_layout with { DefaultWidgetId = value });
            QueueLayoutUpdate(normalized);
        }
    }

    [RelayCommand]
    private void MoveUp(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        var (outcome, updated) = WidgetNavigationPolicy.TryShiftWithinGroup(_layout, widgetId, -1);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            StatusMessage = null;
            QueueLayoutUpdate(updated);
        }
    }

    [RelayCommand]
    private void MoveDown(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        var (outcome, updated) = WidgetNavigationPolicy.TryShiftWithinGroup(_layout, widgetId, +1);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            StatusMessage = null;
            QueueLayoutUpdate(updated);
        }
    }

    [RelayCommand]
    private void MoveToPrimary(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        var (outcome, updated) = WidgetNavigationPolicy.TryMoveToPlacement(_layout, widgetId, WidgetPlacement.Primary);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.PrimaryFull)
        {
            StatusMessage = $"Primary navigation is full ({WidgetLayoutSettings.MaxPrimaryWidgets}/{WidgetLayoutSettings.MaxPrimaryWidgets}). Move a widget to More or Hide first.";
            return;
        }

        if (outcome == WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            StatusMessage = null;
            QueueLayoutUpdate(updated);
        }
    }

    [RelayCommand]
    private void MoveToMore(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        var (outcome, updated) = WidgetNavigationPolicy.TryMoveToPlacement(_layout, widgetId, WidgetPlacement.More);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            StatusMessage = null;
            QueueLayoutUpdate(updated);
        }
    }

    [RelayCommand]
    private void HideWidget(string? widgetId)
    {
        if (string.IsNullOrWhiteSpace(widgetId))
        {
            return;
        }

        var (outcome, updated) = WidgetNavigationPolicy.TryMoveToPlacement(_layout, widgetId, WidgetPlacement.Hidden);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            StatusMessage = widgetId.Equals(WidgetLayoutSettings.ClipboardWidgetId, StringComparison.OrdinalIgnoreCase)
                ? "Clipboard hidden. Existing consent and monitoring state are unchanged."
                : null;
            QueueLayoutUpdate(updated);
        }
    }

    [RelayCommand]
    private void RestoreWidget(string? widgetId) => MoveToMore(widgetId);

    public bool TryReorderOrMove(string sourceWidgetId, WidgetPlacement targetPlacement, int? targetIndex = null)
    {
        var (outcome, updated) = WidgetNavigationPolicy.TryMoveToPlacement(_layout, sourceWidgetId, targetPlacement, targetIndex);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.PrimaryFull)
        {
            StatusMessage = $"Primary navigation is full ({WidgetLayoutSettings.MaxPrimaryWidgets}/{WidgetLayoutSettings.MaxPrimaryWidgets}). Move a widget to More or Hide first.";
            return false;
        }

        if (outcome != WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            return false;
        }

        StatusMessage = null;
        QueueLayoutUpdate(updated);
        return true;
    }

    [RelayCommand]
    private void RequestResetLayout() => IsResetConfirmationVisible = true;

    [RelayCommand]
    private void CancelResetLayout() => IsResetConfirmationVisible = false;

    [RelayCommand]
    public async Task<bool> ConfirmResetLayoutAsync()
    {
        IsResetConfirmationVisible = false;
        StatusMessage = null;

        lock (_stateSync)
        {
            _pendingReset = true;
            _pendingLayout = new WidgetLayoutSettings();
            _resetRev = ++_changeSeq;
            _layoutRev = _resetRev;
        }

        ApplySnapshot(new WidgetLayoutSettings());
        return await TrackWriteAsync(PersistCoreAsync).ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task RetryLoadAsync()
    {
        try
        {
            var loaded = await _settingsService.RetryLoadAsync().ConfigureAwait(false);
            var state = _settingsService.LoadState;
            _uiDispatch(() =>
            {
                if (_disposed)
                {
                    return;
                }

                ApplyLoadState(state);
                ApplySnapshot(loaded.Widgets);
                if (!state.IsReadOnly && !HasAnyPendingLocked())
                {
                    SaveError = null;
                }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = "Could not reload settings. Try again later.";
                }
            });
        }
    }

    public void DiscardPendingChanges()
    {
        lock (_stateSync)
        {
            _pendingReset = false;
            _pendingLayout = null;
            _changeSeq++;
            _layoutRev = _changeSeq;
            _resetRev = _changeSeq;
        }

        var authoritative = _settingsService.Current.Widgets;
        _uiDispatch(() =>
        {
            if (_disposed)
            {
                return;
            }

            SaveError = null;
            StatusMessage = null;
            ApplySnapshot(authoritative);
        });
    }

    public async Task<bool> FlushPendingAsync()
    {
        Task prior;
        lock (_stateSync)
        {
            prior = _activeWrites;
        }

        try
        {
            await prior.ConfigureAwait(false);
        }
        catch
        {
            // Retained pending state retries below.
        }

        bool hasPending;
        lock (_stateSync)
        {
            hasPending = HasAnyPendingLocked();
        }

        if (!hasPending)
        {
            return true;
        }

        if (_settingsService.IsReadOnly)
        {
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = "Settings are in read-only recovery mode and cannot be saved.";
                }
            });
            return false;
        }

        return await TrackWriteAsync(PersistCoreAsync).ConfigureAwait(false);
    }

    private void QueueLayoutUpdate(WidgetLayoutSettings next)
    {
        var normalized = WidgetLayoutValidator.Normalize(next);
        ApplySnapshot(normalized);

        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingLayout = normalized;
            _layoutRev = ++_changeSeq;
        }

        _ = TrackWriteAsync(PersistCoreAsync);
    }

    private async Task<bool> PersistCoreAsync()
    {
        WidgetLayoutSettings? snapshot;
        long rev;
        bool wasReset;
        long resetRev;

        lock (_stateSync)
        {
            snapshot = _pendingLayout;
            rev = _layoutRev;
            wasReset = _pendingReset;
            resetRev = _resetRev;
        }

        if (snapshot is null)
        {
            return true;
        }

        try
        {
            await _settingsService.UpdateAsync(s => s with { Widgets = snapshot }).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (_layoutRev == rev)
                {
                    _pendingLayout = null;
                }

                if (wasReset && _resetRev == resetRev && _layoutRev == rev)
                {
                    _pendingReset = false;
                }

                anyRemaining = HasAnyPendingLocked();
            }

            if (!anyRemaining)
            {
                _uiDispatch(() =>
                {
                    if (!_disposed)
                    {
                        SaveError = null;
                    }
                });
            }

            return !anyRemaining;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var message = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : wasReset
                    ? "Could not reset widget layout. Your changes are retained — retry or discard before closing."
                    : "Could not save widget layout. Your changes are retained — retry or discard before closing.";
            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = message;
                }
            });
            return false;
        }
    }

    private Task<bool> TrackWriteAsync(Func<Task<bool>> operation)
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return Task.FromResult(!HasAnyPendingLocked());
            }

            var prior = _activeWrites;
            var chained = RunAfterAsync(prior, operation);
            _activeWrites = chained;
            return chained;
        }
    }

    private static async Task<bool> RunAfterAsync(Task prior, Func<Task<bool>> operation)
    {
        try
        {
            await prior.ConfigureAwait(false);
        }
        catch
        {
            // Retained pending state retries below.
        }

        return await operation().ConfigureAwait(false);
    }

    private bool HasAnyPendingLocked() => _pendingLayout is not null || _pendingReset;

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        bool keepLocal;
        lock (_stateSync)
        {
            keepLocal = HasAnyPendingLocked();
        }

        if (keepLocal)
        {
            return;
        }

        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplySnapshot(settings.Widgets);
            }
        });
    }

    private void OnLoadStateChanged(object? sender, SettingsLoadState state)
    {
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplyLoadState(state);
            }
        });
    }

    private void ApplyLoadState(SettingsLoadState state)
    {
        IsReadOnly = state.IsReadOnly;
        RecoveryMessage = state.Message;
    }

    private void ApplySnapshot(WidgetLayoutSettings settings)
    {
        var normalized = WidgetLayoutValidator.Normalize(settings);
        _layout = normalized;

        _applying = true;
        try
        {
            AutoShowActiveMedia = normalized.AutoShowActiveMedia;
            DefaultWidgetId = normalized.DefaultWidgetId;

            var primary = WidgetLayoutValidator.GetGroup(normalized, WidgetPlacement.Primary);
            var more = WidgetLayoutValidator.GetGroup(normalized, WidgetPlacement.More);
            var hidden = WidgetLayoutValidator.GetGroup(normalized, WidgetPlacement.Hidden);
            var primaryFull = primary.Count >= WidgetLayoutSettings.MaxPrimaryWidgets;

            PrimaryItems.Clear();
            for (var i = 0; i < primary.Count; i++)
            {
                var entry = primary[i];
                var isHome = string.Equals(entry.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase);
                PrimaryItems.Add(CreateRow(entry, isPrimaryFull: primaryFull, canMoveUp: !isHome && i > 1, canMoveDown: !isHome && i < primary.Count - 1));
            }

            MoreItems.Clear();
            for (var i = 0; i < more.Count; i++)
            {
                MoreItems.Add(CreateRow(more[i], isPrimaryFull: primaryFull, canMoveUp: i > 0, canMoveDown: i < more.Count - 1));
            }

            HiddenItems.Clear();
            for (var i = 0; i < hidden.Count; i++)
            {
                HiddenItems.Add(CreateRow(hidden[i], isPrimaryFull: primaryFull, canMoveUp: i > 0, canMoveDown: i < hidden.Count - 1));
            }

            DefaultWidgetOptions.Clear();
            DefaultWidgetOptions.Add(new DefaultWidgetOption(WidgetLayoutSettings.AutomaticDefaultWidget, "Automatic (existing behavior)"));
            foreach (var entry in primary.Concat(more))
            {
                if (WidgetLayoutSettings.SensitiveWidgetIds.Contains(entry.WidgetId))
                {
                    continue;
                }

                var name = NotchNavigationCatalog.FindByWidgetId(entry.WidgetId)?.DisplayName ?? entry.WidgetId;
                DefaultWidgetOptions.Add(new DefaultWidgetOption(entry.WidgetId, name));
            }

            OnPropertyChanged(nameof(HasMoreItems));
            OnPropertyChanged(nameof(HasHiddenItems));
            OnPropertyChanged(nameof(PrimaryCapacityText));
            OnPropertyChanged(nameof(IsPrimaryFull));
            NotifyClipboardStateChanged();
        }
        finally
        {
            _applying = false;
        }
    }

    private static WidgetLayoutItemViewModel CreateRow(WidgetLayoutEntry entry, bool isPrimaryFull, bool canMoveUp, bool canMoveDown)
    {
        var meta = NotchNavigationCatalog.FindByWidgetId(entry.WidgetId);
        var name = meta?.DisplayName ?? entry.WidgetId;
        var desc = meta?.Description ?? string.Empty;
        var icon = meta?.IconData ?? "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2Z";
        var consent = meta?.RequiresConsent ?? false;
        var isHome = string.Equals(entry.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase);
        return new WidgetLayoutItemViewModel(entry.WidgetId, name, desc, icon, entry.Placement, isHome, consent, isPrimaryFull, canMoveUp, canMoveDown);
    }

    public void Dispose()
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _settingsService.SettingsChanged -= OnSettingsChanged;
        _settingsService.LoadStateChanged -= OnLoadStateChanged;
        if (_clipboardViewModel is not null)
        {
            _clipboardViewModel.PropertyChanged -= OnClipboardViewModelPropertyChanged;
        }
    }

    private static void DefaultUiDispatch(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _ = dispatcher.BeginInvoke(action);
        }
    }
}
