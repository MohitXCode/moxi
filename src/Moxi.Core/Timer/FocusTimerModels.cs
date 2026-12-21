namespace Moxi.Core.Timer;

/// <summary>
/// Active Pomodoro phase.
/// </summary>
public enum FocusPhase
{
    Focus,
    ShortBreak,
    LongBreak,
}

/// <summary>
/// Deterministic lifecycle state of the Focus Timer.
/// </summary>
public enum FocusTimerState
{
    Idle,
    Running,
    Paused,
    Completed,
}

/// <summary>
/// Configurable Focus Timer durations and preferences.
/// Both auto-start flags default to <c>false</c>.
/// </summary>
public sealed record FocusTimerOptions
{
    public const int MinDurationMinutes = 1;
    public const int MaxDurationMinutes = 180;
    public const int DefaultFocusMinutes = 25;
    public const int DefaultShortBreakMinutes = 5;
    public const int DefaultLongBreakMinutes = 15;
    public const int DefaultSessionsBeforeLongBreak = 4;

    public int FocusMinutes { get; init; } = DefaultFocusMinutes;

    public int ShortBreakMinutes { get; init; } = DefaultShortBreakMinutes;

    public int LongBreakMinutes { get; init; } = DefaultLongBreakMinutes;

    public int SessionsBeforeLongBreak { get; init; } = DefaultSessionsBeforeLongBreak;

    public bool AutoStartBreaks { get; init; }

    public bool AutoStartFocus { get; init; }

    public bool NotificationsEnabled { get; init; } = true;

    public bool SoundEnabled { get; init; } = true;

    public TimeSpan GetDuration(FocusPhase phase) => phase switch
    {
        FocusPhase.ShortBreak => TimeSpan.FromMinutes(Math.Clamp(ShortBreakMinutes, MinDurationMinutes, MaxDurationMinutes)),
        FocusPhase.LongBreak => TimeSpan.FromMinutes(Math.Clamp(LongBreakMinutes, MinDurationMinutes, MaxDurationMinutes)),
        _ => TimeSpan.FromMinutes(Math.Clamp(FocusMinutes, MinDurationMinutes, MaxDurationMinutes)),
    };

    public FocusTimerOptions Sanitize() => this with
    {
        FocusMinutes = Math.Clamp(FocusMinutes, MinDurationMinutes, MaxDurationMinutes),
        ShortBreakMinutes = Math.Clamp(ShortBreakMinutes, MinDurationMinutes, MaxDurationMinutes),
        LongBreakMinutes = Math.Clamp(LongBreakMinutes, MinDurationMinutes, MaxDurationMinutes),
        SessionsBeforeLongBreak = Math.Clamp(SessionsBeforeLongBreak, 1, 12),
    };
}

/// <summary>
/// Local-only Focus Timer statistics with explicit daily rollover.
/// </summary>
public sealed record FocusSessionStats
{
    public string TodayDateKey { get; init; } = string.Empty;

    public int TodaySessions { get; init; }

    public int TodayMinutes { get; init; }

    public int TotalSessions { get; init; }

    public int TotalMinutes { get; init; }

    public int CompletedInCycle { get; init; }

    public FocusSessionStats RolloverForDate(DateOnly localDate)
    {
        var key = localDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return string.Equals(TodayDateKey, key, StringComparison.Ordinal)
            ? this
            : this with { TodayDateKey = key, TodaySessions = 0, TodayMinutes = 0 };
    }

    public FocusSessionStats RecordFocusCompletion(int minutes, int cycleLength, DateOnly localDate)
    {
        var rolled = RolloverForDate(localDate);
        var safeMinutes = Math.Max(0, minutes);
        var safeCycle = Math.Clamp(cycleLength, 1, 12);
        var nextInCycle = rolled.CompletedInCycle + 1;
        return rolled with
        {
            TodaySessions = rolled.TodaySessions + 1,
            TodayMinutes = rolled.TodayMinutes + safeMinutes,
            TotalSessions = rolled.TotalSessions + 1,
            TotalMinutes = rolled.TotalMinutes + safeMinutes,
            CompletedInCycle = nextInCycle >= safeCycle ? 0 : nextInCycle,
        };
    }

    public static FocusSessionStats Reset() => new();
}

/// <summary>
/// Immutable persisted snapshot of timer configuration, stats, and recovery state.
/// Written only on meaningful state transitions — never on every tick.
/// </summary>
public sealed record FocusTimerSnapshot
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public FocusTimerOptions Options { get; init; } = new();

    public FocusSessionStats Stats { get; init; } = new();

    public FocusPhase Phase { get; init; } = FocusPhase.Focus;

    public FocusTimerState State { get; init; } = FocusTimerState.Idle;

    public long DurationTicks { get; init; } = TimeSpan.FromMinutes(FocusTimerOptions.DefaultFocusMinutes).Ticks;

    public long RemainingTicks { get; init; } = TimeSpan.FromMinutes(FocusTimerOptions.DefaultFocusMinutes).Ticks;

    public DateTimeOffset? EndsAtUtc { get; init; }

    public string? ActiveSessionId { get; init; }

    public string? LastCompletedSessionId { get; init; }
}

/// <summary>
/// Event payload emitted exactly once when a phase completes naturally.
/// </summary>
public sealed record FocusCompletionEvent(
    string SessionId,
    FocusPhase CompletedPhase,
    int DurationMinutes,
    FocusPhase NextPhase);

/// <summary>
/// Result returned when loading Focus Timer state from local storage.
/// </summary>
public sealed record FocusTimerLoadResult(
    FocusTimerSnapshot? Snapshot,
    bool WasCorrupted = false,
    string? BackupPath = null,
    string? ErrorMessage = null);
