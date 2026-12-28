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
    private readonly Dictionary<string, WidgetLayoutItemViewModel> _rowCache = new(StringComparer.OrdinalIgnoreCase);

    private WidgetLayoutSettings _layout = new();
    private WidgetLayoutSettings? _pendingLayout;
    private bool _pendingReset;
    private long _changeSeq;
    private long _layoutRev;
    private long _resetRev;
    private Task _activeWrites = Task.CompletedTask;
    private bool _applying;
    private bool _disposed;
    private bool _lastClipboardHidden;
    private int _lastPrimaryCount = -1;
    private int _lastMoreCount = -1;
    private int _lastHiddenCount = -1;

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

    [ObservableProperty]
    private bool _isMorePreviewOpen;

    [ObservableProperty]
    private string? _announcementMessage;

    public event EventHandler<string>? WidgetMoved;

    public event EventHandler<string>? AnnouncementRaised;

    public long LayoutVersion { get; private set; }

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

    public string PrimaryCapacityText => $"{PrimaryItems.Count} of {WidgetLayoutSettings.MaxPrimaryWidgets} positions used";

    public string MoreCountText => MoreItems.Count == 1 ? "1 widget" : $"{MoreItems.Count} widgets";

    public string HiddenCountText => HiddenItems.Count == 1 ? "1 widget" : $"{HiddenItems.Count} widgets";

    public bool IsPrimaryFull => PrimaryItems.Count >= WidgetLayoutSettings.MaxPrimaryWidgets;

    public string PrimaryFullHint => IsPrimaryFull
        ? "Primary is full. Move a widget to More or Hide to free a position."
        : string.Empty;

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
            Announce(value
                ? "Automatically show active media enabled."
                : "Automatically show active media disabled.");
        }
    }

    partial void OnDefaultWidgetIdChanged(string value)
    {
        if (!_applying)
        {
            var normalized = WidgetLayoutValidator.Normalize(_layout with { DefaultWidgetId = value });
            QueueLayoutUpdate(normalized);
            var displayName = string.Equals(normalized.DefaultWidgetId, WidgetLayoutSettings.AutomaticDefaultWidget, StringComparison.Ordinal)
                ? "Automatic"
                : NotchNavigationCatalog.FindByWidgetId(normalized.DefaultWidgetId)?.DisplayName ?? normalized.DefaultWidgetId;
            Announce($"Default opening widget set to {displayName}.");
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
            NotifyWidgetMoved(widgetId, "moved up");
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
            NotifyWidgetMoved(widgetId, "moved down");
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
            StatusMessage = $"Primary navigation is full ({WidgetLayoutSettings.MaxPrimaryWidgets} of {WidgetLayoutSettings.MaxPrimaryWidgets} positions used). Move a widget to More or Hide first.";
            Announce(StatusMessage);
            return;
        }

        if (outcome == WidgetNavigationPolicy.MoveOutcome.Applied)
        {
            StatusMessage = null;
            QueueLayoutUpdate(updated);
            NotifyWidgetMoved(widgetId, "moved to Primary");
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
            NotifyWidgetMoved(widgetId, "moved to More");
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
            NotifyWidgetMoved(widgetId, "hidden");
        }
    }

    [RelayCommand]
    private void RestoreWidget(string? widgetId)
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
            NotifyWidgetMoved(widgetId, "restored to More");
        }
    }

    private void NotifyWidgetMoved(string widgetId, string actionDescription)
    {
        var name = NotchNavigationCatalog.FindByWidgetId(widgetId)?.DisplayName ?? widgetId;
        var message = BuildMovementAnnouncement(name, widgetId, actionDescription);
        Announce(message);
        WidgetMoved?.Invoke(this, widgetId);
    }

    private string BuildMovementAnnouncement(string displayName, string widgetId, string actionDescription)
    {
        var primaryIndex = FindWidgetIndex(PrimaryItems, widgetId);
        if (primaryIndex >= 0)
        {
            return $"{displayName} {actionDescription}, position {primaryIndex + 1} of {WidgetLayoutSettings.MaxPrimaryWidgets}.";
        }

        var moreIndex = FindWidgetIndex(MoreItems, widgetId);
        if (moreIndex >= 0)
        {
            if (string.Equals(actionDescription, "restored to More", StringComparison.Ordinal))
            {
                return $"{displayName} restored to More.";
            }

            return $"{displayName} {actionDescription}, position {moreIndex + 1} of {MoreItems.Count} in More.";
        }

        return $"{displayName} {actionDescription}.";
    }

    private static int FindWidgetIndex(ObservableCollection<WidgetLayoutItemViewModel> items, string widgetId)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i].WidgetId, widgetId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private void Announce(string message)
    {
        AnnouncementMessage = message;
        AnnouncementRaised?.Invoke(this, message);
    }

    public bool TryReorderOrMove(string sourceWidgetId, WidgetPlacement targetPlacement, int? targetIndex = null)
    {
        var (outcome, updated) = WidgetNavigationPolicy.TryMoveToPlacement(_layout, sourceWidgetId, targetPlacement, targetIndex);
        if (outcome == WidgetNavigationPolicy.MoveOutcome.PrimaryFull)
        {
            StatusMessage = $"Primary navigation is full ({WidgetLayoutSettings.MaxPrimaryWidgets} of {WidgetLayoutSettings.MaxPrimaryWidgets} positions used). Move a widget to More or Hide first.";
            Announce(StatusMessage);
            return false;
        }

        if (outcome != WidgetNavigationPolicy.MoveOutcome.Applied || updated == _layout)
        {
            return false;
        }

        var previousPlacement = WidgetLayoutValidator.GetPlacement(_layout, sourceWidgetId);
        StatusMessage = null;
        QueueLayoutUpdate(updated);
        var actionDescription = previousPlacement == targetPlacement
            ? "reordered"
            : targetPlacement switch
            {
                WidgetPlacement.Primary => "moved to Primary",
                WidgetPlacement.More => previousPlacement == WidgetPlacement.Hidden ? "restored to More" : "moved to More",
                _ => "hidden",
            };
        NotifyWidgetMoved(sourceWidgetId, actionDescription);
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
        Announce("Widget layout reset to defaults.");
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
        if (normalized == _layout)
        {
            return;
        }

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
            if (_disposed)
            {
                return;
            }

            if (settings.Widgets == _layout)
            {
                return;
            }

            ApplySnapshot(settings.Widgets);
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
        LayoutVersion++;

        _applying = true;
        try
        {
            AutoShowActiveMedia = normalized.AutoShowActiveMedia;
            DefaultWidgetId = normalized.DefaultWidgetId;

            var primary = WidgetLayoutValidator.GetGroup(normalized, WidgetPlacement.Primary);
            var more = WidgetLayoutValidator.GetGroup(normalized, WidgetPlacement.More);
            var hidden = WidgetLayoutValidator.GetGroup(normalized, WidgetPlacement.Hidden);
            var primaryFull = primary.Count >= WidgetLayoutSettings.MaxPrimaryWidgets;

            var hadMore = MoreItems.Count > 0;
            var hadHidden = HiddenItems.Count > 0;

            SyncGroupCollection(PrimaryItems, primary, primaryFull, isPrimaryGroup: true);
            SyncGroupCollection(MoreItems, more, primaryFull, isPrimaryGroup: false);
            SyncGroupCollection(HiddenItems, hidden, primaryFull, isPrimaryGroup: false);

            SyncDefaultWidgetOptions(primary, more);

            if (hadMore != (MoreItems.Count > 0))
            {
                OnPropertyChanged(nameof(HasMoreItems));
            }

            if (hadHidden != (HiddenItems.Count > 0))
            {
                OnPropertyChanged(nameof(HasHiddenItems));
            }

            if (_lastPrimaryCount != PrimaryItems.Count)
            {
                _lastPrimaryCount = PrimaryItems.Count;
                OnPropertyChanged(nameof(PrimaryCapacityText));
                OnPropertyChanged(nameof(IsPrimaryFull));
                OnPropertyChanged(nameof(PrimaryFullHint));
            }

            if (_lastMoreCount != MoreItems.Count)
            {
                _lastMoreCount = MoreItems.Count;
                OnPropertyChanged(nameof(MoreCountText));
            }

            if (_lastHiddenCount != HiddenItems.Count)
            {
                _lastHiddenCount = HiddenItems.Count;
                OnPropertyChanged(nameof(HiddenCountText));
            }

            var clipboardHidden = IsClipboardHidden;
            if (_lastClipboardHidden != clipboardHidden)
            {
                _lastClipboardHidden = clipboardHidden;
                NotifyClipboardStateChanged();
            }
        }
        finally
        {
            _applying = false;
        }
    }

    private void SyncGroupCollection(
        ObservableCollection<WidgetLayoutItemViewModel> target,
        IReadOnlyList<WidgetLayoutEntry> desired,
        bool isPrimaryFull,
        bool isPrimaryGroup)
    {
        // Fast path: same count and same WidgetId order -> update row states in-place without CollectionChanged churn.
        if (target.Count == desired.Count)
        {
            var sameOrder = true;
            for (var i = 0; i < desired.Count; i++)
            {
                if (!string.Equals(target[i].WidgetId, desired[i].WidgetId, StringComparison.OrdinalIgnoreCase))
                {
                    sameOrder = false;
                    break;
                }
            }

            if (sameOrder)
            {
                for (var i = 0; i < desired.Count; i++)
                {
                    var entry = desired[i];
                    var isHome = isPrimaryGroup && string.Equals(entry.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase);
                    target[i].UpdatePlacementState(entry.Placement, isPrimaryFull, !isHome && i > (isPrimaryGroup ? 1 : 0), !isHome && i < desired.Count - 1);
                }

                return;
            }
        }

        // Reconcile in-place using cached WidgetLayoutItemViewModel instances.
        for (var i = target.Count - 1; i >= 0; i--)
        {
            var id = target[i].WidgetId;
            var keep = false;
            for (var j = 0; j < desired.Count; j++)
            {
                if (string.Equals(id, desired[j].WidgetId, StringComparison.OrdinalIgnoreCase))
                {
                    keep = true;
                    break;
                }
            }

            if (!keep)
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var entry = desired[i];
            var isHome = isPrimaryGroup && string.Equals(entry.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase);
            var canMoveUp = !isHome && i > (isPrimaryGroup ? 1 : 0);
            var canMoveDown = !isHome && i < desired.Count - 1;
            var row = GetOrCreateRow(entry, isPrimaryFull, canMoveUp, canMoveDown);

            var existingIndex = target.IndexOf(row);
            if (existingIndex < 0)
            {
                target.Insert(i, row);
            }
            else if (existingIndex != i)
            {
                target.Move(existingIndex, i);
            }
        }
    }

    private WidgetLayoutItemViewModel GetOrCreateRow(
        WidgetLayoutEntry entry,
        bool isPrimaryFull,
        bool canMoveUp,
        bool canMoveDown)
    {
        if (_rowCache.TryGetValue(entry.WidgetId, out var existing))
        {
            existing.UpdatePlacementState(entry.Placement, isPrimaryFull, canMoveUp, canMoveDown);
            return existing;
        }

        var created = CreateRow(entry, isPrimaryFull, canMoveUp, canMoveDown);
        _rowCache[entry.WidgetId] = created;
        return created;
    }

    private void SyncDefaultWidgetOptions(
        IReadOnlyList<WidgetLayoutEntry> primary,
        IReadOnlyList<WidgetLayoutEntry> more)
    {
        var expectedCount = 1;
        for (var i = 0; i < primary.Count; i++)
        {
            if (!WidgetLayoutSettings.SensitiveWidgetIds.Contains(primary[i].WidgetId))
            {
                expectedCount++;
            }
        }

        for (var i = 0; i < more.Count; i++)
        {
            if (!WidgetLayoutSettings.SensitiveWidgetIds.Contains(more[i].WidgetId))
            {
                expectedCount++;
            }
        }

        if (DefaultWidgetOptions.Count == expectedCount)
        {
            var idx = 1;
            var matches = string.Equals(DefaultWidgetOptions[0].WidgetId, WidgetLayoutSettings.AutomaticDefaultWidget, StringComparison.Ordinal);
            for (var i = 0; matches && i < primary.Count; i++)
            {
                if (!WidgetLayoutSettings.SensitiveWidgetIds.Contains(primary[i].WidgetId))
                {
                    matches = string.Equals(DefaultWidgetOptions[idx++].WidgetId, primary[i].WidgetId, StringComparison.OrdinalIgnoreCase);
                }
            }

            for (var i = 0; matches && i < more.Count; i++)
            {
                if (!WidgetLayoutSettings.SensitiveWidgetIds.Contains(more[i].WidgetId))
                {
                    matches = string.Equals(DefaultWidgetOptions[idx++].WidgetId, more[i].WidgetId, StringComparison.OrdinalIgnoreCase);
                }
            }

            if (matches)
            {
                return;
            }
        }

        DefaultWidgetOptions.Clear();
        DefaultWidgetOptions.Add(new DefaultWidgetOption(WidgetLayoutSettings.AutomaticDefaultWidget, "Automatic (Media when active, otherwise Home)"));
        for (var i = 0; i < primary.Count; i++)
        {
            if (!WidgetLayoutSettings.SensitiveWidgetIds.Contains(primary[i].WidgetId))
            {
                var id = primary[i].WidgetId;
                DefaultWidgetOptions.Add(new DefaultWidgetOption(id, NotchNavigationCatalog.FindByWidgetId(id)?.DisplayName ?? id));
            }
        }

        for (var i = 0; i < more.Count; i++)
        {
            if (!WidgetLayoutSettings.SensitiveWidgetIds.Contains(more[i].WidgetId))
            {
                var id = more[i].WidgetId;
                DefaultWidgetOptions.Add(new DefaultWidgetOption(id, NotchNavigationCatalog.FindByWidgetId(id)?.DisplayName ?? id));
            }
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
