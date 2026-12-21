using Moxi.Core.Timer;
using Xunit;

namespace Moxi.UnitTests;

public sealed class FocusTimerEngineTests
{
    [Fact]
    public void StartPauseResumeResetAndSkip_FollowDeterministicTransitions()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        Assert.Equal(FocusPhase.Focus, engine.Phase);
        Assert.Equal(FocusTimerState.Idle, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(25), engine.GetRemaining());

        engine.StartOrResume();
        Assert.Equal(FocusTimerState.Running, engine.State);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(TimeSpan.FromMinutes(15), engine.GetRemaining());

        engine.Pause();
        Assert.Equal(FocusTimerState.Paused, engine.State);
        clock.Advance(TimeSpan.FromMinutes(30)); // Paused time does not elapse
        Assert.Equal(TimeSpan.FromMinutes(15), engine.GetRemaining());

        engine.StartOrResume();
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(TimeSpan.FromMinutes(10), engine.GetRemaining());

        engine.Reset();
        Assert.Equal(FocusTimerState.Idle, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(25), engine.GetRemaining());

        // Skip must NOT count as a completed session.
        var next = engine.SkipPhase();
        Assert.Equal(FocusPhase.ShortBreak, next);
        Assert.Equal(0, engine.Stats.TotalSessions);
    }

    [Fact]
    public void FourSessionCycle_ProgressesToLongBreakAndPreventsDuplicateCompletion()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        for (var i = 1; i <= 4; i++)
        {
            engine.StartOrResume();
            clock.Advance(TimeSpan.FromMinutes(25));
            var completed = engine.AdvanceAndCheckCompletion();
            Assert.NotNull(completed);
            Assert.Equal(FocusPhase.Focus, completed.CompletedPhase);

            // Repeated completion checks must return null and never double-count.
            Assert.Null(engine.AdvanceAndCheckCompletion());
            Assert.Equal(i, engine.Stats.TodaySessions);
            Assert.Equal(i * 25, engine.Stats.TodayMinutes);

            var expectedNext = i == 4 ? FocusPhase.LongBreak : FocusPhase.ShortBreak;
            Assert.Equal(expectedNext, completed.NextPhase);

            if (i < 4)
            {
                engine.SkipPhase(); // Completed -> ShortBreak
                engine.SkipPhase(); // ShortBreak -> Focus
            }
        }

        Assert.Equal(4, engine.Stats.TotalSessions);
        Assert.Equal(100, engine.Stats.TotalMinutes);
        Assert.Equal(0, engine.Stats.CompletedInCycle);
    }

    [Fact]
    public void AutoStartFlags_DefaultFalse_AndAutoAdvanceWhenEnabled()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        Assert.False(engine.Options.AutoStartBreaks);
        Assert.False(engine.Options.AutoStartFocus);

        engine.UpdateOptions(engine.Options with { AutoStartBreaks = true, AutoStartFocus = true });
        engine.StartOrResume();
        clock.Advance(TimeSpan.FromMinutes(25));
        var ev = engine.AdvanceAndCheckCompletion();

        Assert.NotNull(ev);
        Assert.Equal(FocusPhase.ShortBreak, engine.Phase);
        Assert.Equal(FocusTimerState.Running, engine.State);
    }

    [Fact]
    public void Restore_HandlesPausedSessionAndExpiredRunningSessionOnce()
    {
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        // Paused session keeps exact remaining duration.
        var pausedSnap = new FocusTimerSnapshot
        {
            Phase = FocusPhase.Focus,
            State = FocusTimerState.Paused,
            DurationTicks = TimeSpan.FromMinutes(25).Ticks,
            RemainingTicks = TimeSpan.FromMinutes(12).Ticks,
        };
        Assert.Null(engine.Restore(pausedSnap));
        Assert.Equal(FocusTimerState.Paused, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(12), engine.GetRemaining());

        // Running session that expired while asleep/closed completes exactly once.
        var expiredSnap = new FocusTimerSnapshot
        {
            Phase = FocusPhase.Focus,
            State = FocusTimerState.Running,
            DurationTicks = TimeSpan.FromMinutes(25).Ticks,
            RemainingTicks = TimeSpan.FromMinutes(5).Ticks,
            EndsAtUtc = now.AddMinutes(-2),
        };
        var recovered = engine.Restore(expiredSnap);
        Assert.NotNull(recovered);
        Assert.Equal(1, engine.Stats.TotalSessions);
        Assert.Equal(FocusTimerState.Completed, engine.State);
    }

    [Fact]
    public void MidnightRollover_ResetsDailyButPreservesTotalStats()
    {
        var currentDay = new DateOnly(2026, 12, 21);
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 23, 50, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => currentDay);

        engine.StartOrResume();
        clock.Advance(TimeSpan.FromMinutes(25));
        currentDay = new DateOnly(2026, 12, 22);
        var completed = engine.AdvanceAndCheckCompletion();

        Assert.NotNull(completed);
        Assert.Equal(1, engine.Stats.TodaySessions);
        Assert.Equal(1, engine.Stats.TotalSessions);

        // Next day rolls TodaySessions back to 0 while keeping TotalSessions.
        currentDay = new DateOnly(2026, 12, 23);
        Assert.Equal(0, engine.Stats.TodaySessions);
        Assert.Equal(1, engine.Stats.TotalSessions);
    }

    [Theory]
    [InlineData(0, "00:00")]
    [InlineData(59, "00:59")]
    [InlineData(1500, "25:00")]
    [InlineData(3661, "1:01:01")]
    public void FormatTime_FormatsTabularDurations(int seconds, string expected)
    {
        Assert.Equal(expected, FocusTimerEngine.FormatTime(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void WallClockAdjustments_DoNotAffectActiveMonotonicCountdown()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        engine.StartOrResume();
        clock.AdvanceMonotonicOnly(TimeSpan.FromMinutes(5));

        // Manual forward jump of +2 hours must NOT prematurely complete the session.
        clock.ShiftWallClock(TimeSpan.FromHours(2));
        Assert.Null(engine.AdvanceAndCheckCompletion());
        Assert.Equal(FocusTimerState.Running, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(20), engine.GetRemaining());

        // Manual backward jump of -5 hours must NOT extend the session.
        clock.ShiftWallClock(TimeSpan.FromHours(-5));
        Assert.Null(engine.AdvanceAndCheckCompletion());
        Assert.Equal(TimeSpan.FromMinutes(20), engine.GetRemaining());

        // Real monotonic completion after remaining 20 minutes still fires normally.
        clock.AdvanceMonotonicOnly(TimeSpan.FromMinutes(20));
        var completed = engine.AdvanceAndCheckCompletion();
        Assert.NotNull(completed);
        Assert.Equal(1, engine.Stats.TotalSessions);
    }

    [Fact]
    public void ReconcileAfterSystemResume_CompletesUsingUtcDeadlineWhenSleepPausedMonotonic()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        engine.StartOrResume();
        // Simulate sleep where monotonic counter stalled while wall clock advanced 40 minutes.
        clock.ShiftWallClock(TimeSpan.FromMinutes(40));
        var completed = engine.ReconcileAfterSystemResume();

        Assert.NotNull(completed);
        Assert.Equal(FocusTimerState.Completed, engine.State);
        Assert.Equal(1, engine.Stats.TotalSessions);
    }

    [Fact]
    public void Restore_PreservesCompletedStateAndClampsMalformedDurations()
    {
        var now = new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider(now);
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        engine.Restore(new FocusTimerSnapshot
        {
            Phase = FocusPhase.Focus,
            State = FocusTimerState.Completed,
            DurationTicks = TimeSpan.FromHours(999).Ticks, // malformed extreme value
            RemainingTicks = TimeSpan.FromHours(500).Ticks,
            Stats = new FocusSessionStats { CompletedInCycle = 1, TotalSessions = 1, TotalMinutes = 25 },
        });
        Assert.Equal(FocusTimerState.Completed, engine.State);
        Assert.Equal(TimeSpan.Zero, engine.GetRemaining());
        Assert.Equal(TimeSpan.FromMinutes(25), engine.Duration);

        // Starting from Completed Focus transitions to ShortBreak.
        engine.StartOrResume();
        Assert.Equal(FocusPhase.ShortBreak, engine.Phase);
        Assert.Equal(FocusTimerState.Running, engine.State);
    }

    [Fact]
    public void SelectPresetMinutes_PreservesActivePausedAndBreakSessions()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));

        // Idle: applies immediately.
        Assert.True(engine.SelectPresetMinutes(25));
        Assert.Equal(TimeSpan.FromMinutes(25), engine.GetRemaining());

        // Running: preserves remaining time, defers to next focus session.
        engine.StartOrResume();
        clock.AdvanceMonotonicOnly(TimeSpan.FromMinutes(5));
        Assert.False(engine.SelectPresetMinutes(45));
        Assert.Equal(FocusTimerState.Running, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(20), engine.GetRemaining());
        Assert.Equal(45, engine.Options.FocusMinutes);

        // Paused: still preserves remaining time.
        engine.Pause();
        Assert.False(engine.SelectPresetMinutes(15));
        Assert.Equal(FocusTimerState.Paused, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(20), engine.GetRemaining());
        Assert.Equal(15, engine.Options.FocusMinutes);

        // Active break: never terminates the break.
        engine.SkipPhase(); // -> ShortBreak (Idle)
        engine.StartOrResume();
        clock.AdvanceMonotonicOnly(TimeSpan.FromMinutes(1));
        Assert.False(engine.SelectPresetMinutes(60));
        Assert.Equal(FocusPhase.ShortBreak, engine.Phase);
        Assert.Equal(FocusTimerState.Running, engine.State);
        Assert.Equal(TimeSpan.FromMinutes(4), engine.GetRemaining());
        Assert.Equal(60, engine.Options.FocusMinutes);
    }

    private sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _utcNow = start.ToUniversalTime();
        private long _timestamp;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override long GetTimestamp() => _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan delta)
        {
            _utcNow += delta;
            _timestamp += delta.Ticks;
        }

        public void AdvanceMonotonicOnly(TimeSpan delta) => _timestamp += delta.Ticks;

        public void ShiftWallClock(TimeSpan delta) => _utcNow += delta;
    }
}
