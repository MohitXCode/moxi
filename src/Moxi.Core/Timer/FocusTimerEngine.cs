namespace Moxi.Core.Timer;

/// <summary>
/// Deterministic, thread-safe Focus Timer engine using an injectable <see cref="TimeProvider"/>.
/// Uses monotonic timestamps for active countdown accuracy and UTC deadlines for restart/sleep recovery.
/// Prevents duplicate completion events and duplicate statistics counting.
/// </summary>
public sealed class FocusTimerEngine
{
    private readonly Lock _gate = new();
    private readonly TimeProvider _timeProvider;
    private readonly Func<DateOnly> _localDateProvider;

    private FocusTimerOptions _options = new();
    private FocusSessionStats _stats = new();
    private FocusPhase _phase = FocusPhase.Focus;
    private FocusTimerState _state = FocusTimerState.Idle;
    private TimeSpan _duration;
    private TimeSpan _remaining;
    private long _startTimestamp;
    private TimeSpan _startRemaining;
    private DateTimeOffset? _endsAtUtc;
    private string? _activeSessionId;
    private string? _lastCompletedSessionId;
    private DateOnly _cachedLocalDate;
    private string _cachedDateKey = string.Empty;

    public FocusTimerEngine(TimeProvider? timeProvider = null, Func<DateOnly>? localDateProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _localDateProvider = localDateProvider ?? (() => DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime));
        _duration = _options.GetDuration(FocusPhase.Focus);
        _remaining = _duration;
        _stats = RolloverStatsLocked();
    }

    public FocusTimerOptions Options
    {
        get { lock (_gate) { return _options; } }
    }

    public FocusSessionStats Stats
    {
        get
        {
            lock (_gate)
            {
                _stats = RolloverStatsLocked();
                return _stats;
            }
        }
    }

    public FocusPhase Phase
    {
        get { lock (_gate) { return _phase; } }
    }

    public FocusTimerState State
    {
        get { lock (_gate) { return _state; } }
    }

    public TimeSpan Duration
    {
        get { lock (_gate) { return _duration; } }
    }

    public TimeSpan GetRemaining()
    {
        lock (_gate)
        {
            return ComputeRemainingLocked();
        }
    }

    public double GetProgress()
    {
        lock (_gate)
        {
            if (_duration <= TimeSpan.Zero)
            {
                return 0.0;
            }

            var remaining = ComputeRemainingLocked();
            var elapsed = _duration - remaining;
            return Math.Clamp(elapsed.TotalSeconds / _duration.TotalSeconds, 0.0, 1.0);
        }
    }

    public FocusTimerSnapshot CreateSnapshot()
    {
        lock (_gate)
        {
            _stats = RolloverStatsLocked();
            var rem = ComputeRemainingLocked();
            return new FocusTimerSnapshot
            {
                Version = FocusTimerSnapshot.CurrentVersion,
                Options = _options,
                Stats = _stats,
                Phase = _phase,
                State = _state,
                DurationTicks = _duration.Ticks,
                RemainingTicks = rem.Ticks,
                EndsAtUtc = _state == FocusTimerState.Running ? _endsAtUtc : null,
                ActiveSessionId = _state == FocusTimerState.Running ? _activeSessionId : null,
                LastCompletedSessionId = _lastCompletedSessionId,
            };
        }
    }

    /// <summary>
    /// Restores persisted state. If a running session expired while Moxi was closed or asleep,
    /// returns the completion event exactly once without double-counting statistics.
    /// </summary>
    public FocusCompletionEvent? Restore(FocusTimerSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        lock (_gate)
        {
            _options = (snapshot.Options ?? new FocusTimerOptions()).Sanitize();
            _stats = (snapshot.Stats ?? new FocusSessionStats());
            _stats = RolloverStatsLocked();
            _phase = Enum.IsDefined(snapshot.Phase) ? snapshot.Phase : FocusPhase.Focus;
            _lastCompletedSessionId = snapshot.LastCompletedSessionId;

            var fallbackDuration = _options.GetDuration(_phase);
            var maxAllowedTicks = TimeSpan.FromMinutes(FocusTimerOptions.MaxDurationMinutes).Ticks;
            var safeDurationTicks = snapshot.DurationTicks > 0 && snapshot.DurationTicks <= maxAllowedTicks
                ? snapshot.DurationTicks
                : fallbackDuration.Ticks;
            _duration = TimeSpan.FromTicks(safeDurationTicks);

            if (snapshot.State == FocusTimerState.Running && snapshot.EndsAtUtc is DateTimeOffset endsAtUtc)
            {
                var remaining = endsAtUtc - _timeProvider.GetUtcNow();
                if (remaining > _duration)
                {
                    // Guard against backward system clock jumps creating extreme countdowns.
                    remaining = _duration;
                    endsAtUtc = _timeProvider.GetUtcNow() + remaining;
                }

                var sessionId = string.IsNullOrWhiteSpace(snapshot.ActiveSessionId)
                    ? $"restored-{endsAtUtc.ToUnixTimeSeconds()}"
                    : snapshot.ActiveSessionId;

                if (remaining <= TimeSpan.Zero)
                {
                    _activeSessionId = sessionId;
                    return CompleteCurrentPhaseLocked(isRecovery: true);
                }

                _state = FocusTimerState.Running;
                _remaining = remaining;
                _startRemaining = remaining;
                _startTimestamp = _timeProvider.GetTimestamp();
                _endsAtUtc = endsAtUtc;
                _activeSessionId = sessionId;
                return null;
            }

            if (snapshot.State == FocusTimerState.Paused && snapshot.RemainingTicks > 0)
            {
                _state = FocusTimerState.Paused;
                _remaining = TimeSpan.FromTicks(Math.Clamp(snapshot.RemainingTicks, 1, _duration.Ticks));
                _endsAtUtc = null;
                _activeSessionId = null;
                return null;
            }

            if (snapshot.State == FocusTimerState.Completed)
            {
                _state = FocusTimerState.Completed;
                _remaining = TimeSpan.Zero;
                _endsAtUtc = null;
                _activeSessionId = null;
                return null;
            }

            _state = FocusTimerState.Idle;
            _remaining = _duration;
            _endsAtUtc = null;
            _activeSessionId = null;
            return null;
        }
    }

    public void UpdateOptions(FocusTimerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        lock (_gate)
        {
            _options = options.Sanitize();
            if (_state is FocusTimerState.Idle or FocusTimerState.Completed)
            {
                _duration = _options.GetDuration(_phase);
                _remaining = _duration;
            }
        }
    }

    public void SetCustomFocusDuration(int minutes)
    {
        lock (_gate)
        {
            var clamped = Math.Clamp(minutes, FocusTimerOptions.MinDurationMinutes, FocusTimerOptions.MaxDurationMinutes);
            _options = _options with { FocusMinutes = clamped };
            if (_phase == FocusPhase.Focus && _state is FocusTimerState.Idle or FocusTimerState.Completed)
            {
                _duration = TimeSpan.FromMinutes(clamped);
                _remaining = _duration;
            }
        }
    }

    /// <summary>
    /// Updates the configured focus duration. When idle or completed on Focus, applies immediately.
    /// When running, paused, or on an active break, preserves the active session and applies on the next focus session.
    /// Returns <c>true</c> if applied immediately, <c>false</c> if deferred to the next focus session.
    /// </summary>
    public bool SelectPresetMinutes(int minutes)
    {
        lock (_gate)
        {
            var clamped = Math.Clamp(minutes, FocusTimerOptions.MinDurationMinutes, FocusTimerOptions.MaxDurationMinutes);
            _options = _options with { FocusMinutes = clamped };

            if (_state is FocusTimerState.Running or FocusTimerState.Paused)
            {
                return false;
            }

            if (_phase != FocusPhase.Focus && _state == FocusTimerState.Completed)
            {
                return false;
            }

            _phase = FocusPhase.Focus;
            _state = FocusTimerState.Idle;
            _duration = TimeSpan.FromMinutes(clamped);
            _remaining = _duration;
            _endsAtUtc = null;
            _activeSessionId = null;
            return true;
        }
    }

    public void StartOrResume()
    {
        lock (_gate)
        {
            if (_state == FocusTimerState.Running)
            {
                return;
            }

            if (_state == FocusTimerState.Completed)
            {
                _phase = GetNextPhaseLocked(_phase);
                _duration = _options.GetDuration(_phase);
                _remaining = _duration;
            }
            else if (_state == FocusTimerState.Idle || _remaining <= TimeSpan.Zero)
            {
                _duration = _options.GetDuration(_phase);
                _remaining = _duration;
            }

            _state = FocusTimerState.Running;
            _startRemaining = _remaining;
            _startTimestamp = _timeProvider.GetTimestamp();
            _endsAtUtc = _timeProvider.GetUtcNow() + _remaining;
            _activeSessionId ??= Guid.NewGuid().ToString("N");
        }
    }

    public void Pause()
    {
        lock (_gate)
        {
            if (_state != FocusTimerState.Running)
            {
                return;
            }

            _remaining = ComputeRemainingLocked();
            _state = FocusTimerState.Paused;
            _endsAtUtc = null;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _state = FocusTimerState.Idle;
            _duration = _options.GetDuration(_phase);
            _remaining = _duration;
            _endsAtUtc = null;
            _activeSessionId = null;
        }
    }

    /// <summary>
    /// Advances to the next phase without counting the skipped session as completed.
    /// </summary>
    public FocusPhase SkipPhase()
    {
        lock (_gate)
        {
            _phase = GetNextPhaseLocked(_phase);
            _state = FocusTimerState.Idle;
            _duration = _options.GetDuration(_phase);
            _remaining = _duration;
            _endsAtUtc = null;
            _activeSessionId = null;
            return _phase;
        }
    }

    public void ResetStats()
    {
        lock (_gate)
        {
            _stats = FocusSessionStats.Reset();
            _stats = RolloverStatsLocked();
        }
    }

    /// <summary>
    /// Checks whether a running session has elapsed (via monotonic time or UTC deadline after sleep).
    /// Returns a completion event at most once per session.
    /// </summary>
    public FocusCompletionEvent? AdvanceAndCheckCompletion()
    {
        lock (_gate)
        {
            if (_state != FocusTimerState.Running)
            {
                return null;
            }

            var remaining = ComputeRemainingLocked();
            if (remaining > TimeSpan.Zero)
            {
                _remaining = remaining;
                return null;
            }

            return CompleteCurrentPhaseLocked(isRecovery: false);
        }
    }

    /// <summary>
    /// Reconciles an active running session explicitly after system sleep/resume using the UTC deadline,
    /// since monotonic counters may pause during suspend on some Windows hardware.
    /// </summary>
    public FocusCompletionEvent? ReconcileAfterSystemResume()
    {
        lock (_gate)
        {
            if (_state != FocusTimerState.Running)
            {
                return null;
            }

            var monotonicRemaining = ComputeRemainingLocked();
            if (_endsAtUtc is DateTimeOffset endsAtUtc)
            {
                var wallRemaining = endsAtUtc - _timeProvider.GetUtcNow();
                var effective = wallRemaining < monotonicRemaining ? wallRemaining : monotonicRemaining;
                if (effective <= TimeSpan.Zero)
                {
                    return CompleteCurrentPhaseLocked(isRecovery: true);
                }

                _remaining = effective;
                _startRemaining = effective;
                _startTimestamp = _timeProvider.GetTimestamp();
                return null;
            }

            if (monotonicRemaining <= TimeSpan.Zero)
            {
                return CompleteCurrentPhaseLocked(isRecovery: true);
            }

            _remaining = monotonicRemaining;
            return null;
        }
    }

    private FocusSessionStats RolloverStatsLocked()
    {
        var today = _localDateProvider();
        if (today != _cachedLocalDate || string.IsNullOrEmpty(_cachedDateKey))
        {
            _cachedLocalDate = today;
            _cachedDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        }

        return string.Equals(_stats.TodayDateKey, _cachedDateKey, StringComparison.Ordinal)
            ? _stats
            : _stats with { TodayDateKey = _cachedDateKey, TodaySessions = 0, TodayMinutes = 0 };
    }

    private TimeSpan ComputeRemainingLocked()
    {
        if (_state != FocusTimerState.Running)
        {
            return _remaining < TimeSpan.Zero ? TimeSpan.Zero : _remaining;
        }

        // Authoritative monotonic clock during normal execution: immune to manual forward/backward
        // wall-clock adjustments, DST transitions, and time-zone changes.
        var monotonicElapsed = _timeProvider.GetElapsedTime(_startTimestamp);
        var byMonotonic = _startRemaining - monotonicElapsed;
        return byMonotonic <= TimeSpan.Zero ? TimeSpan.Zero : byMonotonic;
    }

    private FocusCompletionEvent? CompleteCurrentPhaseLocked(bool isRecovery)
    {
        var sessionId = _activeSessionId ?? Guid.NewGuid().ToString("N");
        if (string.Equals(_lastCompletedSessionId, sessionId, StringComparison.Ordinal))
        {
            return null;
        }

        _lastCompletedSessionId = sessionId;
        var completedPhase = _phase;
        var completedMinutes = (int)Math.Round(_duration.TotalMinutes);

        if (completedPhase == FocusPhase.Focus)
        {
            _stats = _stats.RecordFocusCompletion(completedMinutes, _options.SessionsBeforeLongBreak, _localDateProvider());
        }

        // Compute next phase AFTER recording completion so session #4 wraps CompletedInCycle -> 0 and selects LongBreak.
        var nextPhase = GetNextPhaseLocked(completedPhase);

        _activeSessionId = null;
        _endsAtUtc = null;
        _remaining = TimeSpan.Zero;

        var shouldAutoStart = !isRecovery && (
            (completedPhase == FocusPhase.Focus && _options.AutoStartBreaks) ||
            (completedPhase != FocusPhase.Focus && _options.AutoStartFocus));

        if (shouldAutoStart)
        {
            _phase = nextPhase;
            _duration = _options.GetDuration(nextPhase);
            _remaining = _duration;
            _state = FocusTimerState.Running;
            _startRemaining = _duration;
            _startTimestamp = _timeProvider.GetTimestamp();
            _endsAtUtc = _timeProvider.GetUtcNow() + _duration;
            _activeSessionId = Guid.NewGuid().ToString("N");
        }
        else
        {
            _state = FocusTimerState.Completed;
        }

        return new FocusCompletionEvent(sessionId, completedPhase, completedMinutes, nextPhase);
    }

    private FocusPhase GetNextPhaseLocked(FocusPhase current)
    {
        if (current != FocusPhase.Focus)
        {
            return FocusPhase.Focus;
        }

        // Note: CompletedInCycle wraps to 0 when the cycle completes, so 0 after a focus completion means LongBreak.
        return _stats.CompletedInCycle == 0 && _stats.TotalSessions > 0
            ? FocusPhase.LongBreak
            : FocusPhase.ShortBreak;
    }

    public static string FormatTime(TimeSpan remaining)
    {
        if (remaining <= TimeSpan.Zero)
        {
            return "00:00";
        }

        var totalSeconds = (int)Math.Ceiling(remaining.TotalSeconds);
        var hours = totalSeconds / 3600;
        var minutes = (totalSeconds % 3600) / 60;
        var seconds = totalSeconds % 60;
        return hours > 0 ? $"{hours}:{minutes:00}:{seconds:00}" : $"{minutes:00}:{seconds:00}";
    }
}
