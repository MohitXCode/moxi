using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Manages General settings bound to the single authoritative <see cref="MoxiSettingsService"/>.
/// Tracks pending slider edits so unrelated updates and stale snapshots never overwrite newer
/// local edits, and tracks in-flight writes so window close and app shutdown flush reliably.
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
        if (!_applyingFromService)
        {
            _ = QueueDiscretePersistAsync(s => s with { HoverToExpand = value });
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
            _ = QueueDiscretePersistAsync(s => s with { RespectReducedMotion = value });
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
            _ = QueueDiscretePersistAsync(s => s with { CalendarFirstDayOfWeek = normalized });
        }
    }

    partial void OnCalendarShowWeekNumbersChanged(bool value)
    {
        if (!_applyingFromService)
        {
            _ = QueueDiscretePersistAsync(s => s with { CalendarShowWeekNumbers = value });
        }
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
                if (!state.IsReadOnly)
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
    /// Cancels any pending debounce delay, flushes pending slider edits, and awaits all active writes.
    /// Returns <see langword="true"/> when all pending preferences persisted cleanly (or none were dirty).
    /// </summary>
    public async Task<bool> FlushPendingAsync()
    {
        CancelDebounce();

        // Wait for any already-running writes first so they don't race against final flush.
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
            // Errors from prior writes are surfaced inline; continue to attempt latest pending values.
        }

        var (hover, hoverRev, collapse, collapseRev) = CapturePendingSliders();
        if (!hover.HasValue && !collapse.HasValue)
        {
            return true;
        }

        if (_settingsService.IsReadOnly)
        {
            return false;
        }

        return await PersistSlidersCoreAsync(hover, hoverRev, collapse, collapseRev).ConfigureAwait(false);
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

                var (hover, hoverRev, collapse, collapseRev) = CapturePendingSliders();
                if (!hover.HasValue && !collapse.HasValue)
                {
                    return;
                }

                await TrackWriteAsync(() => PersistSlidersCoreAsync(hover, hoverRev, collapse, collapseRev))
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer slider adjustment, flush, or disposal.
            }
        }, token);
    }

    private (int? Hover, long HoverRev, int? Collapse, long CollapseRev) CapturePendingSliders()
    {
        lock (_stateSync)
        {
            return (_pendingHoverDelayMs, _hoverDelayRevision, _pendingCollapseDelayMs, _collapseDelayRevision);
        }
    }

    private Task<bool> QueueDiscretePersistAsync(Func<MoxiSettings, MoxiSettings> updater)
    {
        long revision;
        lock (_stateSync)
        {
            if (_disposed)
            {
                return Task.FromResult(true);
            }

            revision = ++_discreteRevision;
        }

        return TrackWriteAsync(() => PersistDiscreteCoreAsync(updater, revision));
    }

    private Task<bool> TrackWriteAsync(Func<Task<bool>> operation)
    {
        lock (_stateSync)
        {
            if (_disposed)
            {
                return Task.FromResult(true);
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
            // Prior failure already reported.
        }

        return await operation().ConfigureAwait(false);
    }

    private async Task<bool> PersistDiscreteCoreAsync(Func<MoxiSettings, MoxiSettings> updater, long revision)
    {
        try
        {
            await _settingsService.UpdateAsync(updater).ConfigureAwait(false);
            _uiDispatch(() =>
            {
                if (_disposed)
                {
                    return;
                }

                long currentRev;
                lock (_stateSync)
                {
                    currentRev = _discreteRevision;
                }

                if (currentRev == revision)
                {
                    SaveError = null;
                }
            });
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var isReadOnly = ex is SettingsReadOnlyException;
            var message = isReadOnly
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save settings. Your previous values were restored.";
            var authoritative = _settingsService.Current;
            _uiDispatch(() =>
            {
                if (_disposed)
                {
                    return;
                }

                long currentRev;
                lock (_stateSync)
                {
                    currentRev = _discreteRevision;
                }

                if (currentRev == revision)
                {
                    ApplySnapshot(authoritative);
                    SaveError = message;
                }
            });
            return false;
        }
    }

    private async Task<bool> PersistSlidersCoreAsync(int? hover, long hoverRev, int? collapse, long collapseRev)
    {
        try
        {
            await _settingsService.UpdateAsync(s =>
            {
                var next = s;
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
            }

            _uiDispatch(() =>
            {
                if (!_disposed)
                {
                    SaveError = null;
                }
            });
            return true;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var isReadOnly = ex is SettingsReadOnlyException;
            var message = isReadOnly
                ? "Settings are in read-only recovery mode and cannot be saved."
                : "Could not save settings. Your previous values were restored.";
            var authoritative = _settingsService.Current;
            var revertHover = false;
            var revertCollapse = false;

            lock (_stateSync)
            {
                if (hover.HasValue && _hoverDelayRevision == hoverRev)
                {
                    _pendingHoverDelayMs = null;
                    revertHover = true;
                }

                if (collapse.HasValue && _collapseDelayRevision == collapseRev)
                {
                    _pendingCollapseDelayMs = null;
                    revertCollapse = true;
                }
            }

            _uiDispatch(() =>
            {
                if (_disposed)
                {
                    return;
                }

                if (revertHover || revertCollapse)
                {
                    ApplySnapshot(authoritative);
                }

                SaveError = message;
            });
            return false;
        }
    }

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
        lock (_stateSync)
        {
            keepHover = _pendingHoverDelayMs.HasValue;
            keepCollapse = _pendingCollapseDelayMs.HasValue;
        }

        _applyingFromService = true;
        try
        {
            HoverToExpand = settings.HoverToExpand;
            if (!keepHover)
            {
                HoverDelayMs = settings.HoverDelayMs;
            }

            if (!keepCollapse)
            {
                CollapseDelayMs = settings.CollapseDelayMs;
            }

            RespectReducedMotion = settings.RespectReducedMotion;
            CalendarFirstDayOfWeek = SettingsValidator.NormalizeCalendarFirstDay(settings.CalendarFirstDayOfWeek);
            CalendarShowWeekNumbers = settings.CalendarShowWeekNumbers;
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
