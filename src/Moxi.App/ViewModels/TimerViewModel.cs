using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Privacy;
using Moxi.Core.Timer;

namespace Moxi.App.ViewModels;

/// <summary>
/// Observable cycle indicator dot for the Pomodoro session tracker.
/// </summary>
public sealed partial class CycleDotViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isCompleted;
}

/// <summary>
/// View model driving Moxi's Focus Timer with a separate monotonic completion timer
/// so sessions complete accurately even when collapsed, hidden, or in the tray.
/// </summary>
public sealed partial class TimerViewModel : ObservableObject, IDisposable
{
    private static readonly SolidColorBrush FocusBrush = CreateFrozenBrush(0x8B, 0x9C, 0xFF);
    private static readonly SolidColorBrush ShortBreakBrush = CreateFrozenBrush(0x66, 0xD9, 0xB3);
    private static readonly SolidColorBrush LongBreakBrush = CreateFrozenBrush(0xB5, 0x9A, 0xFF);
    private static readonly SolidColorBrush PausedBrush = CreateFrozenBrush(0x8E, 0x8E, 0x93);
    private static readonly SolidColorBrush CompletedBrush = CreateFrozenBrush(0x66, 0xD9, 0xB3);

    private readonly FocusTimerEngine _engine;
    private readonly IFocusTimerStore _store;
    private readonly TimeProvider _timeProvider;
    private readonly Action<FocusCompletionEvent, FocusTimerOptions>? _onPhaseCompleted;
    private readonly SynchronizationContext? _uiContext;
    private readonly System.Windows.Threading.Dispatcher? _uiDispatcher;
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private ITimer? _completionTimer;
    private bool _isInitialized;
    private bool _isStorageBlocked;
    private bool _isShuttingDown;
    private bool _disposed;
    private string? _lastNotifiedSessionId;
    private long _stateRevision;
    private long _savedRevision;

    [ObservableProperty]
    private string _timeRemainingText = "25:00";

    [ObservableProperty]
    private string _phaseLabel = "Focus session";

    [ObservableProperty]
    private string _primaryActionLabel = "Start";

    [ObservableProperty]
    private string _statsSummaryText = "Today: 0 sessions · 0 min";

    [ObservableProperty]
    private string _collapsedTimeText = "25:00";

    [ObservableProperty]
    private FocusPhase _phase = FocusPhase.Focus;

    [ObservableProperty]
    private FocusTimerState _state = FocusTimerState.Idle;

    [ObservableProperty]
    private double _progressFraction;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private bool _isActiveForCollapsed;

    [ObservableProperty]
    private bool _isCustomDialogOpen;

    [ObservableProperty]
    private string _customMinutesInput = "25";

    [ObservableProperty]
    private bool _soundEnabled = true;

    [ObservableProperty]
    private bool _notificationsEnabled = true;

    [ObservableProperty]
    private bool _isConfirmingResetStats;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isConfirmingRestoreDefaults;

    [ObservableProperty]
    private string _prefFocusMinutes = "25";

    [ObservableProperty]
    private string _prefShortBreakMinutes = "5";

    [ObservableProperty]
    private string _prefLongBreakMinutes = "15";

    [ObservableProperty]
    private string _prefSessionsBeforeLongBreak = "4";

    [ObservableProperty]
    private bool _prefAutoStartBreaks;

    [ObservableProperty]
    private bool _prefAutoStartFocus;

    [ObservableProperty]
    private bool _prefNotificationsEnabled = true;

    [ObservableProperty]
    private bool _prefSoundEnabled = true;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _isResetting;

    private string _validationErrorMessage = string.Empty;
    private string _storageWarningMessage = string.Empty;
    private string _persistenceErrorMessage = string.Empty;
    private long _persistenceErrorRevision;
    private bool _hasPendingFocusDurationFeedback;
    private long _lastRemainingTotalSeconds = -1;
    private int _lastProgressPercent = -1;
    private int _lastStatsTodaySessions = -1;

    private int _resetInProgress;
    private int _resetGeneration;
    private bool _isLoaded;
    private int _lastCycleTotal = -1;
    private int _lastCycleCompleted = -1;

    [ObservableProperty]
    private int _activePresetMinutes = FocusTimerOptions.DefaultFocusMinutes;

    [ObservableProperty]
    private bool _isCustomPreset;

    [ObservableProperty]
    private string _progressPercentText = "0%";

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _completionBannerText = string.Empty;

    [ObservableProperty]
    private bool _hasCompletionBanner;

    [ObservableProperty]
    private string _feedbackText = string.Empty;

    [ObservableProperty]
    private bool _hasFeedback;

    [ObservableProperty]
    private Brush _accentBrush = FocusBrush;

    [ObservableProperty]
    private Brush _accentTextBrush = FocusBrush;

    public TimerViewModel(
        FocusTimerEngine engine,
        IFocusTimerStore store,
        TimeProvider? timeProvider = null,
        Action<FocusCompletionEvent, FocusTimerOptions>? onPhaseCompleted = null)
    {
        _engine = engine;
        _store = store;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _onPhaseCompleted = onPhaseCompleted;
        _uiContext = SynchronizationContext.Current;
        var appDispatcher = Application.Current?.Dispatcher;
        if (appDispatcher is not null && appDispatcher.CheckAccess())
        {
            _uiDispatcher = appDispatcher;
        }

        RebuildCycleDots();
        SyncFromEngine();
    }

    public System.Collections.ObjectModel.ObservableCollection<CycleDotViewModel> CycleDots { get; } = [];

    public int FocusMinutes => _engine.Options.FocusMinutes;

    public bool IsStorageBlocked => _isStorageBlocked;

    public IAsyncRelayCommand PrimaryActionCommand => StartOrPauseCommand;

    public Brush EffectiveAccentBrush => AccentBrush;

    partial void OnAccentBrushChanged(Brush value) => OnPropertyChanged(nameof(EffectiveAccentBrush));

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_isInitialized || _disposed)
        {
            return;
        }

        _isInitialized = true;
        try
        {
            var loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(true);
            _isLoaded = true;

            if (loaded.WasCorrupted)
            {
                _isStorageBlocked = true;
                var baseMsg = string.IsNullOrWhiteSpace(loaded.ErrorMessage)
                    ? "Timer storage is corrupted. Backup kept."
                    : loaded.ErrorMessage;
                _storageWarningMessage = $"{baseMsg} Reset in Settings → Data to recover.";
                RefreshErrorState();
                SyncFromEngine();
                return;
            }

            if (loaded.Snapshot is not null)
            {
                var recoveredCompletion = _engine.Restore(loaded.Snapshot);
                SyncFromEngine();
                if (recoveredCompletion is not null)
                {
                    Interlocked.Increment(ref _stateRevision);
                    HandleCompletion(recoveredCompletion);
                    await PersistStateAsync(cancellationToken).ConfigureAwait(true);
                }
                else if (_engine.State == FocusTimerState.Running)
                {
                    ScheduleCompletionCallback();
                }
            }
            else
            {
                SyncFromEngine();
            }
        }
        catch
        {
            _isInitialized = false;
            throw;
        }
    }

    public void RefreshVisualTick()
    {
        if (_disposed)
        {
            return;
        }

        var completed = _engine.AdvanceAndCheckCompletion();
        SyncFromEngine();
        if (completed is not null)
        {
            Interlocked.Increment(ref _stateRevision);
            HandleCompletion(completed);
            _ = PersistStateAsync();
        }
    }

    public void HandleSystemResumed()
    {
        if (_disposed)
        {
            return;
        }

        // Reconcile explicitly against UTC deadline after system sleep/resume.
        var completed = _engine.ReconcileAfterSystemResume();
        SyncFromEngine();
        if (completed is not null)
        {
            Interlocked.Increment(ref _stateRevision);
            HandleCompletion(completed);
            _ = PersistStateAsync();
        }
        else if (_engine.State == FocusTimerState.Running)
        {
            ScheduleCompletionCallback();
        }
    }

    [RelayCommand]
    public async Task StartOrPauseAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        HasCompletionBanner = false;
        if (_engine.State == FocusTimerState.Running)
        {
            _engine.Pause();
            CancelCompletionCallback();
        }
        else
        {
            _engine.StartOrResume();
            ScheduleCompletionCallback();
        }

        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    public async Task ResetAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        HasCompletionBanner = false;
        CancelCompletionCallback();
        _engine.Reset();
        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    public async Task SkipPhaseAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        HasCompletionBanner = false;
        CancelCompletionCallback();
        _engine.SkipPhase();
        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    public async Task SelectPresetAsync(object? parameter)
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        if (parameter is not null && int.TryParse(parameter.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes))
        {
            var clamped = Math.Clamp(minutes, FocusTimerOptions.MinDurationMinutes, FocusTimerOptions.MaxDurationMinutes);
            if (clamped == _engine.Options.FocusMinutes &&
                _engine.Phase == FocusPhase.Focus &&
                _engine.State == FocusTimerState.Idle &&
                _engine.Duration == TimeSpan.FromMinutes(clamped))
            {
                IsCustomDialogOpen = false;
                ClearError();
                return;
            }

            var appliedNow = _engine.SelectPresetMinutes(clamped);
            var focusStr = _engine.Options.FocusMinutes.ToString(CultureInfo.InvariantCulture);
            if (!string.Equals(CustomMinutesInput, focusStr, StringComparison.Ordinal))
            {
                CustomMinutesInput = focusStr;
            }

            IsCustomDialogOpen = false;
            ClearError();
            if (appliedNow)
            {
                HasCompletionBanner = false;
                CancelCompletionCallback();
                _hasPendingFocusDurationFeedback = false;
            }
            else
            {
                _hasPendingFocusDurationFeedback = true;
            }

            Interlocked.Increment(ref _stateRevision);
            SyncFromEngine();
            await PersistStateAsync();
        }
    }

    [RelayCommand]
    private void ToggleCustomDialog()
    {
        CustomMinutesInput = _engine.Options.FocusMinutes.ToString(CultureInfo.InvariantCulture);
        ClearError();
        IsCustomDialogOpen = !IsCustomDialogOpen;
    }

    [RelayCommand]
    public async Task ApplyCustomDurationAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        var raw = CustomMinutesInput?.Trim() ?? string.Empty;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) ||
            minutes < FocusTimerOptions.MinDurationMinutes ||
            minutes > FocusTimerOptions.MaxDurationMinutes)
        {
            SetError($"Enter {FocusTimerOptions.MinDurationMinutes}–{FocusTimerOptions.MaxDurationMinutes} minutes.");
            return;
        }

        ClearError();
        var appliedNow = _engine.SelectPresetMinutes(minutes);
        IsCustomDialogOpen = false;
        if (appliedNow)
        {
            HasCompletionBanner = false;
            CancelCompletionCallback();
            _hasPendingFocusDurationFeedback = false;
        }
        else
        {
            _hasPendingFocusDurationFeedback = true;
        }

        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    private async Task ToggleSoundAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        var opts = _engine.Options;
        _engine.UpdateOptions(opts with { SoundEnabled = !opts.SoundEnabled });
        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    private void RequestResetStats() => IsConfirmingResetStats = true;

    [RelayCommand]
    private void CancelResetStats() => IsConfirmingResetStats = false;

    [RelayCommand]
    private async Task ConfirmResetStatsAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        _engine.ResetStats();
        IsConfirmingResetStats = false;
        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    private void ToggleSettings()
    {
        if (!IsSettingsOpen)
        {
            var opts = _engine.Options;
            PrefFocusMinutes = opts.FocusMinutes.ToString(CultureInfo.InvariantCulture);
            PrefShortBreakMinutes = opts.ShortBreakMinutes.ToString(CultureInfo.InvariantCulture);
            PrefLongBreakMinutes = opts.LongBreakMinutes.ToString(CultureInfo.InvariantCulture);
            PrefSessionsBeforeLongBreak = opts.SessionsBeforeLongBreak.ToString(CultureInfo.InvariantCulture);
            PrefAutoStartBreaks = opts.AutoStartBreaks;
            PrefAutoStartFocus = opts.AutoStartFocus;
            PrefNotificationsEnabled = opts.NotificationsEnabled;
            PrefSoundEnabled = opts.SoundEnabled;
            IsConfirmingRestoreDefaults = false;
            IsCustomDialogOpen = false;
            ClearError();
        }
        else
        {
            IsConfirmingRestoreDefaults = false;
            ClearError();
        }

        IsSettingsOpen = !IsSettingsOpen;
    }

    [RelayCommand]
    public async Task ApplyPreferencesAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        if (!TryParseRange(PrefFocusMinutes, FocusTimerOptions.MinDurationMinutes, FocusTimerOptions.MaxDurationMinutes, out var focus) ||
            !TryParseRange(PrefShortBreakMinutes, FocusTimerOptions.MinDurationMinutes, FocusTimerOptions.MaxDurationMinutes, out var shortBreak) ||
            !TryParseRange(PrefLongBreakMinutes, FocusTimerOptions.MinDurationMinutes, FocusTimerOptions.MaxDurationMinutes, out var longBreak) ||
            !TryParseRange(PrefSessionsBeforeLongBreak, 1, 12, out var cycle))
        {
            SetError($"Durations: {FocusTimerOptions.MinDurationMinutes}–{FocusTimerOptions.MaxDurationMinutes}m · Cycle: 1–12.");
            return;
        }

        ClearError();
        var updated = new FocusTimerOptions
        {
            FocusMinutes = focus,
            ShortBreakMinutes = shortBreak,
            LongBreakMinutes = longBreak,
            SessionsBeforeLongBreak = cycle,
            AutoStartBreaks = PrefAutoStartBreaks,
            AutoStartFocus = PrefAutoStartFocus,
            NotificationsEnabled = PrefNotificationsEnabled,
            SoundEnabled = PrefSoundEnabled,
        };

        var prevFocusMinutes = _engine.Options.FocusMinutes;
        // Engine updates options without interrupting an active running session.
        _engine.UpdateOptions(updated);
        if (_engine.Options.FocusMinutes != prevFocusMinutes &&
            (_engine.State is FocusTimerState.Running or FocusTimerState.Paused || _engine.Phase != FocusPhase.Focus))
        {
            _hasPendingFocusDurationFeedback = true;
        }

        IsSettingsOpen = false;
        IsConfirmingRestoreDefaults = false;
        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    private void RequestRestoreDefaults() => IsConfirmingRestoreDefaults = true;

    [RelayCommand]
    private void CancelRestoreDefaults() => IsConfirmingRestoreDefaults = false;

    [RelayCommand]
    private async Task ConfirmRestoreDefaultsAsync()
    {
        if (Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        var prevFocusMinutes = _engine.Options.FocusMinutes;
        var defaults = new FocusTimerOptions();
        _engine.UpdateOptions(defaults);
        if (_engine.Options.FocusMinutes != prevFocusMinutes &&
            (_engine.State is FocusTimerState.Running or FocusTimerState.Paused || _engine.Phase != FocusPhase.Focus))
        {
            _hasPendingFocusDurationFeedback = true;
        }

        PrefFocusMinutes = defaults.FocusMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PrefShortBreakMinutes = defaults.ShortBreakMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PrefLongBreakMinutes = defaults.LongBreakMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PrefSessionsBeforeLongBreak = defaults.SessionsBeforeLongBreak.ToString(System.Globalization.CultureInfo.InvariantCulture);
        PrefAutoStartBreaks = defaults.AutoStartBreaks;
        PrefAutoStartFocus = defaults.AutoStartFocus;
        PrefNotificationsEnabled = defaults.NotificationsEnabled;
        PrefSoundEnabled = defaults.SoundEnabled;
        IsConfirmingRestoreDefaults = false;
        ClearError();
        Interlocked.Increment(ref _stateRevision);
        SyncFromEngine();
        await PersistStateAsync();
    }

    private static bool TryParseRange(string raw, int min, int max, out int value) =>
        int.TryParse(raw?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;

    public void SyncFromEngine()
    {
        var remaining = _engine.GetRemaining();
        var stats = _engine.Stats;
        var focusMins = _engine.Options.FocusMinutes;

        Phase = _engine.Phase;
        State = _engine.State;

        var totalSeconds = remaining <= TimeSpan.Zero ? 0L : (long)Math.Ceiling(remaining.TotalSeconds);
        if (totalSeconds != _lastRemainingTotalSeconds)
        {
            _lastRemainingTotalSeconds = totalSeconds;
            var formatted = FocusTimerEngine.FormatTime(remaining);
            TimeRemainingText = formatted;
            CollapsedTimeText = formatted;
        }

        ProgressFraction = _engine.GetProgress();
        var percentInt = State == FocusTimerState.Completed
            ? 100
            : (int)Math.Floor(Math.Clamp(ProgressFraction, 0.0, 1.0) * 100);
        if (percentInt != _lastProgressPercent)
        {
            _lastProgressPercent = percentInt;
            ProgressPercentText = $"{percentInt}%";
        }

        IsRunning = State == FocusTimerState.Running;
        IsPaused = State == FocusTimerState.Paused;
        IsActiveForCollapsed = State is FocusTimerState.Running or FocusTimerState.Paused;
        SoundEnabled = _engine.Options.SoundEnabled;
        NotificationsEnabled = _engine.Options.NotificationsEnabled;

        var isPreset = focusMins is 15 or 25 or 45 or 60;
        ActivePresetMinutes = isPreset ? focusMins : 0;
        IsCustomPreset = !isPreset;

        // Derive deferred preset feedback from authoritative engine state.
        if (Phase == FocusPhase.Focus && State is FocusTimerState.Running or FocusTimerState.Paused)
        {
            if (_engine.Duration != _engine.Options.GetDuration(FocusPhase.Focus))
            {
                _hasPendingFocusDurationFeedback = true;
                SetFeedbackText($"Next focus · {focusMins} min");
            }
            else
            {
                _hasPendingFocusDurationFeedback = false;
                SetFeedbackText(string.Empty);
            }
        }
        else if (Phase == FocusPhase.Focus && State == FocusTimerState.Idle)
        {
            _hasPendingFocusDurationFeedback = false;
            SetFeedbackText(string.Empty);
        }
        else if (_hasPendingFocusDurationFeedback)
        {
            SetFeedbackText($"Next focus · {focusMins} min");
        }
        else
        {
            SetFeedbackText(string.Empty);
        }

        PhaseLabel = State switch
        {
            FocusTimerState.Paused => Phase switch
            {
                FocusPhase.ShortBreak => "Short break · Paused",
                FocusPhase.LongBreak => "Long break · Paused",
                _ => "Paused",
            },
            FocusTimerState.Completed => "Complete",
            _ => Phase switch
            {
                FocusPhase.ShortBreak => "Short break",
                FocusPhase.LongBreak => "Long break",
                _ => "Focus",
            },
        };

        PrimaryActionLabel = State switch
        {
            FocusTimerState.Running => "Pause",
            FocusTimerState.Paused => "Resume",
            FocusTimerState.Completed => Phase == FocusPhase.Focus ? "Start break" : "Start focus",
            _ => "Start",
        };

        AccentBrush = ResolveAccentBrush(Phase, State);
        AccentTextBrush = ResolveAccentTextBrush(Phase, State);

        if (stats.TodaySessions != _lastStatsTodaySessions)
        {
            _lastStatsTodaySessions = stats.TodaySessions;
            var sessionWord = stats.TodaySessions == 1 ? "session" : "sessions";
            StatsSummaryText = $"{stats.TodaySessions} focus {sessionWord} today";
        }

        RebuildCycleDots();
    }

    public void RefreshThemeBrushes()
    {
        AccentBrush = ResolveAccentBrush(Phase, State);
        AccentTextBrush = ResolveAccentTextBrush(Phase, State);
    }

    private static Brush ResolveAccentTextBrush(FocusPhase phase, FocusTimerState state)
    {
        if (Application.Current is { } app)
        {
            var key = state switch
            {
                FocusTimerState.Paused => "MoxiMutedTextBrush",
                FocusTimerState.Completed => "MoxiSuccessBrush",
                _ => phase switch
                {
                    FocusPhase.ShortBreak => "MoxiSuccessBrush",
                    FocusPhase.LongBreak => "MoxiAccentTextBrush",
                    _ => "MoxiAccentTextBrush",
                },
            };

            if (app.TryFindResource(key) is Brush resourceBrush)
            {
                return resourceBrush;
            }
        }

        return ResolveAccentBrush(phase, state);
    }

    private static Brush ResolveAccentBrush(FocusPhase phase, FocusTimerState state)
    {
        if (Application.Current is { } app)
        {
            var key = state switch
            {
                FocusTimerState.Paused => "MoxiMutedTextBrush",
                FocusTimerState.Completed => "MoxiSuccessBrush",
                _ => phase switch
                {
                    FocusPhase.ShortBreak => "MoxiSuccessBrush",
                    FocusPhase.LongBreak => "MoxiInfoBrush",
                    _ => "MoxiAccentBrush",
                },
            };

            if (app.TryFindResource(key) is Brush resourceBrush)
            {
                return resourceBrush;
            }
        }

        return state switch
        {
            FocusTimerState.Paused => PausedBrush,
            FocusTimerState.Completed => CompletedBrush,
            _ => phase switch
            {
                FocusPhase.ShortBreak => ShortBreakBrush,
                FocusPhase.LongBreak => LongBreakBrush,
                _ => FocusBrush,
            },
        };
    }

    public async Task PersistStateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _isStorageBlocked || _isShuttingDown || Volatile.Read(ref _resetInProgress) != 0)
        {
            return;
        }

        await PersistCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Flushes any pending timer state changes during application shutdown and prevents further writes.
    /// Waits safely for any in-flight save to finish before returning.
    /// Returns <c>false</c> when storage is blocked/corrupted or saving fails.
    /// </summary>
    public async Task<bool> FlushPendingSavesAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return true;
        }

        if (_isStorageBlocked)
        {
            return false;
        }

        _isShuttingDown = true;
        CancelCompletionCallback();
        return await PersistCoreAsync(cancellationToken, force: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores normal timer operation and completion scheduling when the user cancels exit.
    /// </summary>
    public void CancelShutdown()
    {
        if (_disposed)
        {
            return;
        }

        _isShuttingDown = false;
        if (_engine.State == FocusTimerState.Running)
        {
            ScheduleCompletionCallback();
        }
    }

    private async Task<bool> PersistCoreAsync(CancellationToken cancellationToken, bool force = false)
    {
        var acquired = false;
        long targetRevision = 0;
        try
        {
            await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            if (_disposed || _isStorageBlocked || Volatile.Read(ref _resetInProgress) != 0)
            {
                return false;
            }

            targetRevision = Volatile.Read(ref _stateRevision);
            if (!force && targetRevision > 0 && targetRevision == Volatile.Read(ref _savedRevision))
            {
                return true;
            }

            var snapshot = _engine.CreateSnapshot();
            await _store.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _savedRevision, targetRevision);
            PostToUi(() => ClearPersistenceErrorIfCurrent(targetRevision));
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PostToUi(() => SetPersistenceError("Could not save timer state locally.", targetRevision));
            return false;
        }
        finally
        {
            if (acquired)
            {
                _saveGate.Release();
            }
        }
    }

    private void RebuildCycleDots()
    {
        var total = Math.Clamp(_engine.Options.SessionsBeforeLongBreak, 1, 12);
        var completed = _engine.Stats.CompletedInCycle;
        if (_lastCycleTotal == total && _lastCycleCompleted == completed)
        {
            return;
        }

        _lastCycleTotal = total;
        _lastCycleCompleted = completed;

        if (CycleDots.Count != total)
        {
            CycleDots.Clear();
            for (var i = 0; i < total; i++)
            {
                CycleDots.Add(new CycleDotViewModel());
            }
        }

        for (var i = 0; i < total; i++)
        {
            CycleDots[i].IsCompleted = i < completed;
        }
    }

    private void ScheduleCompletionCallback()
    {
        CancelCompletionCallback();
        if (_disposed || _engine.State != FocusTimerState.Running)
        {
            return;
        }

        var due = _engine.GetRemaining();
        if (due <= TimeSpan.Zero)
        {
            due = TimeSpan.FromMilliseconds(50);
        }

        var gen = Volatile.Read(ref _resetGeneration);
        _completionTimer = _timeProvider.CreateTimer(OnCompletionTimerFired, gen, due, Timeout.InfiniteTimeSpan);
    }

    private void OnCompletionTimerFired(object? state)
    {
        if (_disposed || (state is int gen && gen != Volatile.Read(ref _resetGeneration)))
        {
            return;
        }

        var completed = _engine.AdvanceAndCheckCompletion();
        PostToUi(() =>
        {
            if (_disposed || (state is int postGen && postGen != Volatile.Read(ref _resetGeneration)))
            {
                return;
            }

            SyncFromEngine();
            if (completed is not null)
            {
                Interlocked.Increment(ref _stateRevision);
                HandleCompletion(completed);
                _ = PersistStateAsync();
            }
            else if (_engine.State == FocusTimerState.Running)
            {
                ScheduleCompletionCallback();
            }
        });
    }

    private void HandleCompletion(FocusCompletionEvent completion)
    {
        if (string.Equals(_lastNotifiedSessionId, completion.SessionId, StringComparison.Ordinal))
        {
            return;
        }

        _lastNotifiedSessionId = completion.SessionId;
        CancelCompletionCallback();

        CompletionBannerText = completion.CompletedPhase switch
        {
            FocusPhase.Focus => "Focus complete",
            FocusPhase.ShortBreak => "Short break done",
            FocusPhase.LongBreak => "Long break done",
            _ => "Complete",
        };
        HasCompletionBanner = true;

        _onPhaseCompleted?.Invoke(completion, _engine.Options);

        if (_engine.State == FocusTimerState.Running)
        {
            // Auto-start preference started the next phase automatically.
            ScheduleCompletionCallback();
        }
    }

    /// <summary>
    /// Stops any active timer, deletes persisted timer files first, and resets timer state and statistics
    /// only after primary storage cleanup succeeds.
    /// </summary>
    public async Task<DataManagementResult> ResetAllStateAsync(
        Func<Task<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>>? deleteFilesAsync = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return DataManagementResult.Fail("Timer view model is disposed.");
        }

        if (!_isLoaded)
        {
            return DataManagementResult.Fail("Focus Timer is still initializing. Wait for loading to complete before resetting.");
        }

        if (Interlocked.CompareExchange(ref _resetInProgress, 1, 0) != 0)
        {
            return DataManagementResult.Fail("Focus Timer reset is already in progress.");
        }

        PostToUi(() => IsResetting = true);
        var acquired = false;
        try
        {
            await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            cancellationToken.ThrowIfCancellationRequested();

            // Invalidate any queued completion callbacks BEFORE awaiting disk deletion.
            CancelCompletionCallback();
            Interlocked.Increment(ref _resetGeneration);

            var allOk = true;
            IReadOnlyList<string> failed = [];

            if (deleteFilesAsync is not null)
            {
                var result = await deleteFilesAsync().ConfigureAwait(false);
                allOk = result.Ok;
                failed = result.Failed;

                if (!result.PrimaryDeleted)
                {
                    // Preserve timer state and reconcile once if timer expired while deletion was pending.
                    if (_engine.State == FocusTimerState.Running)
                    {
                        var expiredDuringReset = _engine.AdvanceAndCheckCompletion();
                        PostToUi(() =>
                        {
                            if (_disposed)
                            {
                                return;
                            }

                            SyncFromEngine();
                            if (expiredDuringReset is not null)
                            {
                                HandleCompletion(expiredDuringReset);
                            }
                            else if (_engine.State == FocusTimerState.Running)
                            {
                                ScheduleCompletionCallback();
                            }
                        });
                    }

                    return DataManagementResult.Fail(
                        "Could not remove local Focus Timer storage. Your timer state was preserved.",
                        partial: false,
                        failedItems: failed);
                }
            }
            else
            {
                var fresh = new FocusTimerEngine(_timeProvider);
                await _store.SaveAsync(fresh.CreateSnapshot(), cancellationToken).ConfigureAwait(false);
            }

            _lastNotifiedSessionId = null;
            _isStorageBlocked = false;
            _storageWarningMessage = string.Empty;
            _persistenceErrorMessage = string.Empty;
            _persistenceErrorRevision = 0;
            _validationErrorMessage = string.Empty;
            _hasPendingFocusDurationFeedback = false;
            _engine.Reset();
            _engine.ResetStats();

            var rev = Interlocked.Increment(ref _stateRevision);
            Volatile.Write(ref _savedRevision, rev);

            PostToUi(() =>
            {
                if (_disposed)
                {
                    return;
                }

                HasCompletionBanner = false;
                CompletionBannerText = string.Empty;
                RefreshErrorState();
                ClearFeedback();
                SyncFromEngine();
            });

            if (!allOk)
            {
                return DataManagementResult.Fail(
                    "Timer state was reset, but some backup files could not be removed.",
                    partial: true,
                    failedItems: failed);
            }

            return DataManagementResult.Ok("Focus Timer state and statistics have been reset.");
        }
        catch (OperationCanceledException)
        {
            if (_engine.State == FocusTimerState.Running)
            {
                var expiredDuringCancel = _engine.AdvanceAndCheckCompletion();
                PostToUi(() =>
                {
                    if (_disposed)
                    {
                        return;
                    }

                    SyncFromEngine();
                    if (expiredDuringCancel is not null)
                    {
                        HandleCompletion(expiredDuringCancel);
                    }
                    else if (_engine.State == FocusTimerState.Running)
                    {
                        ScheduleCompletionCallback();
                    }
                });
            }

            return DataManagementResult.Cancelled("Focus Timer reset was cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return DataManagementResult.Fail("Could not reset Focus Timer storage cleanly.");
        }
        finally
        {
            if (acquired)
            {
                _saveGate.Release();
            }

            Interlocked.Exchange(ref _resetInProgress, 0);
            PostToUi(() => IsResetting = false);
        }
    }

    private void CancelCompletionCallback()
    {
        var timer = Interlocked.Exchange(ref _completionTimer, null);
        timer?.Dispose();
    }

    public void SetError(string message)
    {
        _validationErrorMessage = message ?? string.Empty;
        RefreshErrorState();
    }

    public void ClearError()
    {
        _validationErrorMessage = string.Empty;
        RefreshErrorState();
    }

    private void SetPersistenceError(string message, long revision)
    {
        if (Volatile.Read(ref _savedRevision) > revision)
        {
            return;
        }

        _persistenceErrorMessage = message;
        _persistenceErrorRevision = revision;
        RefreshErrorState();
    }

    private void ClearPersistenceErrorIfCurrent(long savedRevision)
    {
        if (savedRevision >= _persistenceErrorRevision)
        {
            _persistenceErrorMessage = string.Empty;
            _persistenceErrorRevision = 0;
            RefreshErrorState();
        }
    }

    private void RefreshErrorState()
    {
        var effective = !string.IsNullOrEmpty(_validationErrorMessage)
            ? _validationErrorMessage
            : _isStorageBlocked && !string.IsNullOrEmpty(_storageWarningMessage)
                ? _storageWarningMessage
                : _persistenceErrorMessage;

        ErrorMessage = effective;
        HasError = !string.IsNullOrEmpty(effective);
    }

    public void ShowFeedback(string message)
    {
        _hasPendingFocusDurationFeedback = !string.IsNullOrEmpty(message);
        SetFeedbackText(message);
        SyncFromEngine();
    }

    public void ClearFeedback()
    {
        _hasPendingFocusDurationFeedback = false;
        SetFeedbackText(string.Empty);
        SyncFromEngine();
    }

    private void SetFeedbackText(string message)
    {
        if (!string.Equals(FeedbackText, message, StringComparison.Ordinal))
        {
            FeedbackText = message;
        }

        var has = !string.IsNullOrEmpty(message);
        if (HasFeedback != has)
        {
            HasFeedback = has;
        }
    }

    private void PostToUi(Action action)
    {
        if (_uiDispatcher is not null && !_uiDispatcher.HasShutdownStarted && !_uiDispatcher.HasShutdownFinished)
        {
            if (_uiDispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                _uiDispatcher.BeginInvoke(action);
            }

            return;
        }

        if (_uiContext is not null)
        {
            if (SynchronizationContext.Current == _uiContext)
            {
                action();
            }
            else
            {
                _uiContext.Post(_ => action(), null);
            }

            return;
        }

        action();
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelCompletionCallback();
        // Do not dispose _saveGate while an async save might still hold it; GC reclaims WaitHandle-free SemaphoreSlim.
    }
}
