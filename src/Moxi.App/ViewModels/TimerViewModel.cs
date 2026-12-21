using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
    private readonly SemaphoreSlim _saveGate = new(1, 1);

    private ITimer? _completionTimer;
    private bool _isInitialized;
    private bool _isStorageBlocked;
    private bool _disposed;
    private string? _lastNotifiedSessionId;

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
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private string _completionBannerText = string.Empty;

    [ObservableProperty]
    private bool _hasCompletionBanner;

    [ObservableProperty]
    private Brush _accentBrush = FocusBrush;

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

        RebuildCycleDots();
        SyncFromEngine();
    }

    public System.Collections.ObjectModel.ObservableCollection<CycleDotViewModel> CycleDots { get; } = [];

    public int FocusMinutes => _engine.Options.FocusMinutes;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_isInitialized || _disposed)
        {
            return;
        }

        _isInitialized = true;
        var loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(true);

        if (loaded.WasCorrupted)
        {
            _isStorageBlocked = true;
            SetError(loaded.ErrorMessage ?? "Timer storage corrupted. Backup preserved.");
            SyncFromEngine();
            return;
        }

        if (loaded.Snapshot is not null)
        {
            var recoveredCompletion = _engine.Restore(loaded.Snapshot);
            SyncFromEngine();
            if (recoveredCompletion is not null)
            {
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

        var completed = _engine.AdvanceAndCheckCompletion();
        SyncFromEngine();
        if (completed is not null)
        {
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

        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    public async Task ResetAsync()
    {
        HasCompletionBanner = false;
        CancelCompletionCallback();
        _engine.Reset();
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    public async Task SkipPhaseAsync()
    {
        HasCompletionBanner = false;
        CancelCompletionCallback();
        _engine.SkipPhase();
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    public async Task SelectPresetAsync(object? parameter)
    {
        if (parameter is not null && int.TryParse(parameter.ToString(), out var minutes))
        {
            HasCompletionBanner = false;
            CancelCompletionCallback();
            _engine.SelectPresetMinutes(minutes);
            CustomMinutesInput = minutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
            IsCustomDialogOpen = false;
            SyncFromEngine();
            await PersistStateAsync();
        }
    }

    [RelayCommand]
    private void ToggleCustomDialog()
    {
        CustomMinutesInput = _engine.Options.FocusMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture);
        IsCustomDialogOpen = !IsCustomDialogOpen;
    }

    [RelayCommand]
    public async Task ApplyCustomDurationAsync()
    {
        if (!int.TryParse(CustomMinutesInput.Trim(), out var minutes) ||
            minutes < FocusTimerOptions.MinDurationMinutes ||
            minutes > FocusTimerOptions.MaxDurationMinutes)
        {
            SetError($"Enter {FocusTimerOptions.MinDurationMinutes}–{FocusTimerOptions.MaxDurationMinutes} minutes.");
            return;
        }

        ClearError();
        HasCompletionBanner = false;
        CancelCompletionCallback();
        _engine.SelectPresetMinutes(minutes);
        IsCustomDialogOpen = false;
        SyncFromEngine();
        await PersistStateAsync();
    }

    [RelayCommand]
    private async Task ToggleSoundAsync()
    {
        var opts = _engine.Options;
        _engine.UpdateOptions(opts with { SoundEnabled = !opts.SoundEnabled });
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
        _engine.ResetStats();
        IsConfirmingResetStats = false;
        SyncFromEngine();
        await PersistStateAsync();
    }

    public void SyncFromEngine()
    {
        var remaining = _engine.GetRemaining();
        var formatted = FocusTimerEngine.FormatTime(remaining);
        var stats = _engine.Stats;

        Phase = _engine.Phase;
        State = _engine.State;
        TimeRemainingText = formatted;
        CollapsedTimeText = formatted;
        ProgressFraction = _engine.GetProgress();
        IsRunning = State == FocusTimerState.Running;
        IsPaused = State == FocusTimerState.Paused;
        IsActiveForCollapsed = State is FocusTimerState.Running or FocusTimerState.Paused;
        SoundEnabled = _engine.Options.SoundEnabled;
        NotificationsEnabled = _engine.Options.NotificationsEnabled;

        PhaseLabel = Phase switch
        {
            FocusPhase.ShortBreak => "Short break",
            FocusPhase.LongBreak => "Long break",
            _ => State == FocusTimerState.Paused ? "Focus paused" : "Focus session",
        };

        PrimaryActionLabel = State switch
        {
            FocusTimerState.Running => "Pause",
            FocusTimerState.Paused => "Resume",
            FocusTimerState.Completed => Phase == FocusPhase.Focus ? "Start break" : "Start focus",
            _ => "Start",
        };

        AccentBrush = State switch
        {
            FocusTimerState.Paused => PausedBrush,
            FocusTimerState.Completed => CompletedBrush,
            _ => Phase switch
            {
                FocusPhase.ShortBreak => ShortBreakBrush,
                FocusPhase.LongBreak => LongBreakBrush,
                _ => FocusBrush,
            },
        };

        var sessionWord = stats.TodaySessions == 1 ? "session" : "sessions";
        StatsSummaryText = $"Today: {stats.TodaySessions} {sessionWord} · {stats.TodayMinutes} min";

        RebuildCycleDots();
    }

    public async Task PersistStateAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _isStorageBlocked)
        {
            return;
        }

        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var snapshot = _engine.CreateSnapshot();
            await _store.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
            PostToUi(ClearError);
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation during shutdown.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            PostToUi(() => SetError("Could not save timer state locally."));
        }
        finally
        {
            _saveGate.Release();
        }
    }

    private void RebuildCycleDots()
    {
        var total = Math.Clamp(_engine.Options.SessionsBeforeLongBreak, 1, 12);
        var completed = _engine.Stats.CompletedInCycle;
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

        _completionTimer = _timeProvider.CreateTimer(OnCompletionTimerFired, null, due, Timeout.InfiniteTimeSpan);
    }

    private void OnCompletionTimerFired(object? state)
    {
        if (_disposed)
        {
            return;
        }

        var completed = _engine.AdvanceAndCheckCompletion();
        PostToUi(() =>
        {
            if (_disposed)
            {
                return;
            }

            SyncFromEngine();
            if (completed is not null)
            {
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

    private void CancelCompletionCallback()
    {
        var timer = Interlocked.Exchange(ref _completionTimer, null);
        timer?.Dispose();
    }

    public void SetError(string message)
    {
        ErrorMessage = message;
        HasError = !string.IsNullOrEmpty(message);
    }

    public void ClearError()
    {
        ErrorMessage = string.Empty;
        HasError = false;
    }

    private void PostToUi(Action action)
    {
        if (_uiContext is null || SynchronizationContext.Current == _uiContext)
        {
            action();
        }
        else
        {
            _uiContext.Post(_ => action(), null);
        }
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
        _saveGate.Dispose();
    }
}
