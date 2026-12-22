using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;
using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels.Settings;

public sealed record DefaultWidgetOption(string WidgetId, string DisplayName);

/// <summary>
/// Manages customizable widget navigation layout, visibility, default opening widget,
/// automatic media switching, and transactional reset bound to <see cref="MoxiSettingsService"/>.
/// </summary>
public sealed partial class WidgetsSettingsViewModel : ObservableObject, IDisposable
{
    public const string DragDataFormat = "Moxi.WidgetLayoutItemId";

    private static readonly Dictionary<string, (string Name, string Description, string IconData, bool RequiresConsent)> Metadata =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [WidgetLayoutSettings.HomeWidgetId] = ("Home", "Live clock, date, and safe fallback destination.", "M10,20V14H14V20H19V12H22L12,3L2,12H5V20H10Z", false),
            [WidgetLayoutSettings.MediaWidgetId] = ("Media", "System-wide playback controls via Windows GSMTC.", "M12,3V13.55A4,4 0 1,0 14,17V7H18V3H12Z", false),
            [WidgetLayoutSettings.NotesWidgetId] = ("Quick Notes", "Encrypted local plain-text notes with autosave.", "M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20M8,12H16V14H8V12M8,16H13V18H8V16Z", false),
            [WidgetLayoutSettings.TimerWidgetId] = ("Focus Timer", "Pomodoro timer with background alerts.", "M12,20A7,7 0 0,1 5,13A7,7 0 0,1 12,6A7,7 0 0,1 19,13A7,7 0 0,1 12,20M11,14H13V8H11M15,1H9V3H15V1Z", false),
            [WidgetLayoutSettings.ClipboardWidgetId] = ("Clipboard", "Opt-in memory-only text history.", "M19,3H14.82C14.4,1.84 13.3,1 12,1C10.7,1 9.6,1.84 9.18,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5A2,2 0 0,0 19,3M12,3A1,1 0 0,1 13,4A1,1 0 0,1 12,5A1,1 0 0,1 11,4A1,1 0 0,1 12,3M7,7H17V5H19V19H5V5H7V7Z", true),
            [WidgetLayoutSettings.ShelfWidgetId] = ("File Shelf", "Temporary memory-only local file references.", "M10,4H4C2.89,4 2,4.89 2,6V18A2,2 0 0,0 4,20H20A2,2 0 0,0 22,18V8C22,6.89 21.1,6 20,6H12L10,4Z", false),
            [WidgetLayoutSettings.CalendarWidgetId] = ("Calendar", "Offline monthly date grid with ISO week numbers.", "M19,19H5V8H19M16,1V3H8V1H6V3H5C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5C21,3.89 20.1,3 19,3H18V1", false),
            [WidgetLayoutSettings.MonitorWidgetId] = ("System Monitor", "Live CPU, memory, network, disk, and battery metrics.", "M3,13H6L8,6L12,18L15,11L17,13H21V15H16L15,14L12,21L8,9L7,15H3V13Z", false),
        };

    private readonly MoxiSettingsService _settingsService;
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

    public WidgetsSettingsViewModel(
        MoxiSettingsService settingsService,
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

        ApplySnapshot(_settingsService.Current.Widgets);
        ApplyLoadState(_settingsService.LoadState);
        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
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

                var name = Metadata.TryGetValue(entry.WidgetId, out var meta) ? meta.Name : entry.WidgetId;
                DefaultWidgetOptions.Add(new DefaultWidgetOption(entry.WidgetId, name));
            }

            OnPropertyChanged(nameof(HasMoreItems));
            OnPropertyChanged(nameof(HasHiddenItems));
            OnPropertyChanged(nameof(PrimaryCapacityText));
            OnPropertyChanged(nameof(IsPrimaryFull));
        }
        finally
        {
            _applying = false;
        }
    }

    private static WidgetLayoutItemViewModel CreateRow(WidgetLayoutEntry entry, bool isPrimaryFull, bool canMoveUp, bool canMoveDown)
    {
        var (name, desc, icon, consent) = Metadata.TryGetValue(entry.WidgetId, out var meta)
            ? meta
            : (entry.WidgetId, string.Empty, "M12,2A10,10 0 1,0 22,12A10,10 0 0,0 12,2Z", false);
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
