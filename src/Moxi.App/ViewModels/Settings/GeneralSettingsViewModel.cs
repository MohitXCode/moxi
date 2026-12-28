using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Manages General settings bound to the single authoritative <see cref="MoxiSettingsService"/>.
/// Retains pending and failed edits until successfully persisted or explicitly discarded,
/// prevents unrelated snapshots from overwriting newer edits, and tracks every outstanding write.
/// </summary>
public sealed partial class GeneralSettingsViewModel : ObservableObject, IDisposable
{
    private readonly MoxiSettingsService _settingsService;
    private readonly Action<Action> _uiDispatch;
    private readonly TimeSpan _debounceDelay;
    private readonly object _stateSync = new();

    private CancellationTokenSource? _debounceCts;
    private Task _activeWrites = Task.CompletedTask;
    private int? _pendingHoverDelayMs;
    private int? _pendingCollapseDelayMs;
    private long _hoverDelayRevision;
    private long _collapseDelayRevision;
    private readonly Dictionary<string, (Func<MoxiSettings, MoxiSettings> Apply, long Revision)> _pendingDiscrete = new(StringComparer.Ordinal);
    private long _discreteRevision;
    private bool _applyingFromService;
    private bool _disposed;

    [ObservableProperty]
    private bool _hoverToExpand = true;

    [ObservableProperty]
    private int _hoverDelayMs = MoxiSettings.DefaultHoverDelayMs;

    [ObservableProperty]
    private int _collapseDelayMs = MoxiSettings.DefaultCollapseDelayMs;

    [ObservableProperty]
    private bool _respectReducedMotion = true;

    [ObservableProperty]
    private string _calendarFirstDayOfWeek = "System";

    [ObservableProperty]
    private bool _calendarShowWeekNumbers;

    [ObservableProperty]
    private string? _saveError;

    [ObservableProperty]
    private bool _isReadOnly;

    [ObservableProperty]
    private string? _recoveryMessage;

    public GeneralSettingsViewModel(
        MoxiSettingsService settingsService,
        TimeSpan? debounceDelay = null,
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(250);
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

        ApplySnapshot(_settingsService.Current);
        ApplyLoadState(_settingsService.LoadState);
        _settingsService.SettingsChanged += OnSettingsChanged;
        _settingsService.LoadStateChanged += OnLoadStateChanged;
    }

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool HasRecoveryBanner => !string.IsNullOrEmpty(RecoveryMessage);

    public bool CanEdit => !IsReadOnly;

    public bool IsHoverDelayDisabled => !HoverToExpand;

    public bool HasPendingSliderChanges
    {
        get
        {
            lock (_stateSync)
            {
                return _pendingHoverDelayMs.HasValue || _pendingCollapseDelayMs.HasValue;
            }
        }
    }

    public bool HasPendingChanges
    {
        get
        {
            lock (_stateSync)
            {
                return _pendingHoverDelayMs.HasValue
                    || _pendingCollapseDelayMs.HasValue
                    || _pendingDiscrete.Count > 0
                    || !_activeWrites.IsCompleted;
            }
        }
    }

    public bool IsFirstDaySystem
    {
        get => CalendarFirstDayOfWeek == "System";
        set
        {
            if (value)
            {
                CalendarFirstDayOfWeek = "System";
            }
        }
    }

    public bool IsFirstDayMonday
    {
        get => CalendarFirstDayOfWeek == "Monday";
        set
        {
            if (value)
            {
                CalendarFirstDayOfWeek = "Monday";
            }
        }
    }

    public bool IsFirstDaySunday
    {
        get => CalendarFirstDayOfWeek == "Sunday";
        set
        {
            if (value)
            {
                CalendarFirstDayOfWeek = "Sunday";
            }
        }
    }

    public string HoverDelayText => $"{HoverDelayMs} ms";

    public string CollapseDelayText => $"{CollapseDelayMs} ms";

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnRecoveryMessageChanged(string? value) => OnPropertyChanged(nameof(HasRecoveryBanner));

    partial void OnIsReadOnlyChanged(bool value) => OnPropertyChanged(nameof(CanEdit));

    partial void OnHoverToExpandChanged(bool value)
    {
        OnPropertyChanged(nameof(IsHoverDelayDisabled));
        if (!_applyingFromService)
        {
            QueueDiscretePersist(nameof(HoverToExpand), s => s with { HoverToExpand = value });
        }
    }

    partial void OnHoverDelayMsChanged(int value)
    {
        OnPropertyChanged(nameof(HoverDelayText));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, MoxiSettings.MinHoverDelayMs, MoxiSettings.MaxHoverDelayMs);
            lock (_stateSync)
            {
                _pendingHoverDelayMs = clamped;
                _hoverDelayRevision++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapseDelayMsChanged(int value)
    {
        OnPropertyChanged(nameof(CollapseDelayText));
        if (!_applyingFromService)
        {
            var clamped = Math.Clamp(value, MoxiSettings.MinCollapseDelayMs, MoxiSettings.MaxCollapseDelayMs);
            lock (_stateSync)
            {
                _pendingCollapseDelayMs = clamped;
                _collapseDelayRevision++;
            }

            ScheduleDebouncedPersist();
        }
    }

    partial void OnRespectReducedMotionChanged(bool value)
    {
        if (!_applyingFromService)
        {
            QueueDiscretePersist(nameof(RespectReducedMotion), s => s with { RespectReducedMotion = value });
        }
    }

    partial void OnCalendarFirstDayOfWeekChanged(string value)
    {
        OnPropertyChanged(nameof(IsFirstDaySystem));
        OnPropertyChanged(nameof(IsFirstDayMonday));
        OnPropertyChanged(nameof(IsFirstDaySunday));
        if (!_applyingFromService)
        {
            var normalized = SettingsValidator.NormalizeCalendarFirstDay(value);
            QueueDiscretePersist(nameof(CalendarFirstDayOfWeek), s => s with { CalendarFirstDayOfWeek = normalized });
        }
    }

    partial void OnCalendarShowWeekNumbersChanged(bool value)
    {
        if (!_applyingFromService)
        {
            QueueDiscretePersist(nameof(CalendarShowWeekNumbers), s => s with { CalendarShowWeekNumbers = value });
        }
    }

    /// <summary>
    /// Explicitly discards all pending or failed local edits and reverts the UI to authoritative persisted state.
    /// </summary>
    public void DiscardPendingChanges()
    {
        CancelDebounce();
        lock (_stateSync)
        {
            _pendingHoverDelayMs = null;
            _pendingCollapseDelayMs = null;
            _hoverDelayRevision++;
            _collapseDelayRevision++;
            _pendingDiscrete.Clear();
            _discreteRevision++;
        }

        var authoritative = _settingsService.Current;
        _uiDispatch(() =>
        {
            if (_disposed)
            {
                return;
            }

            ApplySnapshot(authoritative);
            SaveError = null;
        });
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
                ApplySnapshot(loaded);
                if (!state.IsReadOnly && !HasAnyPendingEdits())
                {
                    SaveError = null;
                }
            });
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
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

    /// <summary>
    /// Cancels any pending debounce delay, awaits all active writes, and persists all pending/failed edits
    /// without requiring the user to re-edit them. Returns <see langword="true"/> only when zero unresolved edits remain.
    /// </summary>
    public async Task<bool> FlushPendingAsync()
    {
        CancelDebounce();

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
            // Errors from prior writes leave their pending intent intact so we retry below.
        }

        if (!HasAnyPendingEdits())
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

        return await TrackWriteAsync(FlushPendingBatchCoreAsync).ConfigureAwait(false);
    }

    private async Task<bool> FlushPendingBatchCoreAsync()
    {
        int? hover;
        long hoverRev;
        int? collapse;
        long collapseRev;
        List<(string Key, Func<MoxiSettings, MoxiSettings> Apply, long Revision)> discrete;

        lock (_stateSync)
        {
            hover = _pendingHoverDelayMs;
            hoverRev = _hoverDelayRevision;
            collapse = _pendingCollapseDelayMs;
            collapseRev = _collapseDelayRevision;
            discrete = _pendingDiscrete
                .Select(kv => (kv.Key, kv.Value.Apply, kv.Value.Revision))
                .ToList();
        }

        if (!hover.HasValue && !collapse.HasValue && discrete.Count == 0)
        {
            return true;
        }

        try
        {
            await _settingsService.UpdateAsync(s =>
            {
                var next = s;
                foreach (var entry in discrete)
                {
                    next = entry.Apply(next);
                }

                if (hover.HasValue)
                {
                    next = next with { HoverDelayMs = hover.Value };
                }

                if (collapse.HasValue)
                {
                    next = next with { CollapseDelayMs = collapse.Value };
                }

                return next;
            }).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (hover.HasValue && _hoverDelayRevision == hoverRev)
                {
                    _pendingHoverDelayMs = null;
                }

                if (collapse.HasValue && _collapseDelayRevision == collapseRev)
                {
                    _pendingCollapseDelayMs = null;
                }

                foreach (var entry in discrete)
                {
                    if (_pendingDiscrete.TryGetValue(entry.Key, out var current) && current.Revision == entry.Revision)
                    {
                        _pendingDiscrete.Remove(entry.Key);
                    }
                }

                anyRemaining = _pendingHoverDelayMs.HasValue
                    || _pendingCollapseDelayMs.HasValue
                    || _pendingDiscrete.Count > 0;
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
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var message = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save settings. Your changes are retained — retry or discard before closing.";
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

    private void ScheduleDebouncedPersist()
    {
        CancellationToken token;
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_debounceDelay, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                await TrackWriteAsync(FlushPendingBatchCoreAsync).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer slider adjustment, flush, or disposal.
            }
        }, token);
    }

    private void QueueDiscretePersist(string key, Func<MoxiSettings, MoxiSettings> updater)
    {
        long revision;
        lock (_stateSync)
        {
            if (_disposed)
            {
                return;
            }

            revision = ++_discreteRevision;
            _pendingDiscrete[key] = (updater, revision);
        }

        _ = TrackWriteAsync(() => PersistSingleDiscreteCoreAsync(key, updater, revision));
    }

    private async Task<bool> PersistSingleDiscreteCoreAsync(string key, Func<MoxiSettings, MoxiSettings> updater, long revision)
    {
        try
        {
            await _settingsService.UpdateAsync(updater).ConfigureAwait(false);

            bool anyRemaining;
            lock (_stateSync)
            {
                if (_pendingDiscrete.TryGetValue(key, out var current) && current.Revision == revision)
                {
                    _pendingDiscrete.Remove(key);
                }

                anyRemaining = _pendingHoverDelayMs.HasValue
                    || _pendingCollapseDelayMs.HasValue
                    || _pendingDiscrete.Count > 0;
            }

            // Do not silently clear an unresolved error from another failed pending edit.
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

            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Retain pending edit so FlushPendingAsync / Retry saves the user's intended value.
            var message = ex is SettingsReadOnlyException
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save settings. Your changes are retained — retry or discard before closing.";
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
                return Task.FromResult(!HasAnyPendingEditsLocked());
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
            // Prior failure retained its pending edit.
        }

        return await operation().ConfigureAwait(false);
    }

    private bool HasAnyPendingEdits()
    {
        lock (_stateSync)
        {
            return HasAnyPendingEditsLocked();
        }
    }

    private bool HasAnyPendingEditsLocked() =>
        _pendingHoverDelayMs.HasValue
        || _pendingCollapseDelayMs.HasValue
        || _pendingDiscrete.Count > 0;

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplySnapshot(settings);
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

    private void ApplySnapshot(MoxiSettings settings)
    {
        bool keepHover;
        bool keepCollapse;
        bool keepHoverToggle;
        bool keepReducedMotion;
        bool keepFirstDay;
        bool keepWeekNumbers;

        lock (_stateSync)
        {
            keepHover = _pendingHoverDelayMs.HasValue;
            keepCollapse = _pendingCollapseDelayMs.HasValue;
            keepHoverToggle = _pendingDiscrete.ContainsKey(nameof(HoverToExpand));
            keepReducedMotion = _pendingDiscrete.ContainsKey(nameof(RespectReducedMotion));
            keepFirstDay = _pendingDiscrete.ContainsKey(nameof(CalendarFirstDayOfWeek));
            keepWeekNumbers = _pendingDiscrete.ContainsKey(nameof(CalendarShowWeekNumbers));
        }

        _applyingFromService = true;
        try
        {
            if (!keepHoverToggle)
            {
                HoverToExpand = settings.HoverToExpand;
            }

            if (!keepHover)
            {
                HoverDelayMs = settings.HoverDelayMs;
            }

            if (!keepCollapse)
            {
                CollapseDelayMs = settings.CollapseDelayMs;
            }

            if (!keepReducedMotion)
            {
                RespectReducedMotion = settings.RespectReducedMotion;
            }

            if (!keepFirstDay)
            {
                CalendarFirstDayOfWeek = SettingsValidator.NormalizeCalendarFirstDay(settings.CalendarFirstDayOfWeek);
            }

            if (!keepWeekNumbers)
            {
                CalendarShowWeekNumbers = settings.CalendarShowWeekNumbers;
            }
        }
        finally
        {
            _applyingFromService = false;
        }
    }

    private void CancelDebounce()
    {
        lock (_stateSync)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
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
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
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
