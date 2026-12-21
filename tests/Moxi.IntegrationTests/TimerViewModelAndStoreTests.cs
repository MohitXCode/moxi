using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Timer;
using Moxi.Platform.Windows.Timer;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class TimerViewModelAndStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _timerPath;

    public TimerViewModelAndStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MoxiTimerTests", Guid.NewGuid().ToString("N"));
        _timerPath = Path.Combine(_tempDir, "timer.json");
    }

    [Fact]
    public async Task WindowsFocusTimerStore_RoundTripsAtomically_AndBacksUpCorruptedFile()
    {
        using var store = new WindowsFocusTimerStore(_timerPath);
        var snap = new FocusTimerSnapshot
        {
            Options = new FocusTimerOptions { FocusMinutes = 45, ShortBreakMinutes = 10 },
            Stats = new FocusSessionStats { TodayDateKey = "2026-12-21", TodaySessions = 2, TodayMinutes = 90, TotalSessions = 5, TotalMinutes = 225, CompletedInCycle = 2 },
            Phase = FocusPhase.Focus,
            State = FocusTimerState.Paused,
            DurationTicks = TimeSpan.FromMinutes(45).Ticks,
            RemainingTicks = TimeSpan.FromMinutes(20).Ticks,
        };

        await store.SaveAsync(snap);
        var loaded = await store.LoadAsync();
        Assert.False(loaded.WasCorrupted);
        Assert.NotNull(loaded.Snapshot);
        Assert.Equal(45, loaded.Snapshot.Options.FocusMinutes);
        Assert.Equal(5, loaded.Snapshot.Stats.TotalSessions);

        // Corrupted JSON must be backed up and never silently reset.
        await File.WriteAllTextAsync(_timerPath, "{ not-valid-json");
        var corrupt = await store.LoadAsync();
        Assert.True(corrupt.WasCorrupted);
        Assert.NotNull(corrupt.BackupPath);
        Assert.True(File.Exists(corrupt.BackupPath));
    }

    [Fact]
    public async Task TimerViewModel_CompletionNotificationFiresOnce_AndPresetsValidate()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();
        var notifications = new List<FocusCompletionEvent>();

        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();

        vm.CustomMinutesInput = "999";
        await vm.ApplyCustomDurationAsync();
        Assert.True(vm.HasError);

        await vm.SelectPresetAsync("15");
        Assert.Equal("15:00", vm.TimeRemainingText);
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        Assert.True(vm.IsRunning);

        clock.Advance(TimeSpan.FromMinutes(15));
        vm.RefreshVisualTick();
        vm.RefreshVisualTick();

        Assert.Single(notifications);
        Assert.Equal(FocusTimerState.Completed, vm.State);
        Assert.Equal("Today: 1 session · 15 min", vm.StatsSummaryText);
    }

    [Fact]
    public async Task TimerViewModel_PersistenceFailure_ShowsErrorWithoutCrashing()
    {
        var engine = new FocusTimerEngine();
        var store = new InMemoryTimerStore { FailSave = true };
        using var vm = new TimerViewModel(engine, store);
        await vm.InitializeAsync();

        await vm.StartOrPauseCommand.ExecuteAsync(null);
        Assert.True(vm.HasError);
        Assert.True(vm.IsRunning);
    }

    [Fact]
    public async Task TimerViewModel_BackgroundTimerCallback_CompletesWithoutVisualTick()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();
        var notifications = new List<FocusCompletionEvent>();

        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();
        await vm.SelectPresetAsync("1");
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        Assert.Equal(1, clock.ActiveTimerCount);

        // Advance clock and fire the scheduled ITimer directly — NEVER call RefreshVisualTick().
        clock.AdvanceAndFireTimers(TimeSpan.FromMinutes(1));

        Assert.Single(notifications);
        Assert.Equal(FocusTimerState.Completed, vm.State);
        Assert.Equal("Today: 1 session · 1 min", vm.StatsSummaryText);
    }

    [Fact]
    public async Task TimerViewModel_PreferencesAndShutdownFlush_PreserveRunningSessionAndStopWrites()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();

        using var vm = new TimerViewModel(engine, store, clock);
        await vm.InitializeAsync();
        await vm.StartOrPauseCommand.ExecuteAsync(null);

        // Changing preferences while running must NOT discard the running session.
        vm.ToggleSettingsCommand.Execute(null);
        vm.PrefFocusMinutes = "50";
        vm.PrefAutoStartBreaks = true;
        await vm.ApplyPreferencesAsync();
        Assert.True(vm.IsRunning);
        Assert.Equal(50, engine.Options.FocusMinutes);
        Assert.True(engine.Options.AutoStartBreaks);

        // Shutdown flush persists final state and blocks subsequent writes.
        Assert.True(await vm.FlushPendingSavesAsync());
        var countAtShutdown = store.SaveCount;
        await vm.PersistStateAsync();
        Assert.Equal(countAtShutdown, store.SaveCount);
    }

    [Fact]
    public async Task TimerViewModel_FailedShutdownFlush_CancelRestoresTimerAndRetrySucceeds()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore { FailSave = false };
        var notifications = new List<FocusCompletionEvent>();

        using var vm = new TimerViewModel(engine, store, clock, (ev, _) => notifications.Add(ev));
        await vm.InitializeAsync();
        await vm.SelectPresetAsync("1");
        await vm.StartOrPauseCommand.ExecuteAsync(null);

        // Simulate write failure on shutdown.
        store.FailSave = true;
        Assert.False(await vm.FlushPendingSavesAsync());
        Assert.True(vm.HasError);

        // Cancel exit: timer resumes normal operation and completion scheduling without duplicates.
        vm.CancelShutdown();
        Assert.Equal(1, clock.ActiveTimerCount);

        store.FailSave = false;
        Assert.True(await vm.FlushPendingSavesAsync());
        Assert.False(vm.HasError);
        Assert.NotNull(store.Saved);
    }

    [Fact]
    public async Task TimerViewModel_PresetChangeWhileRunning_ShowsFeedbackAndKeepsSession()
    {
        var clock = new ControllableTimeProvider(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
        var engine = new FocusTimerEngine(clock, () => new DateOnly(2026, 12, 21));
        var store = new InMemoryTimerStore();

        using var vm = new TimerViewModel(engine, store, clock);
        await vm.InitializeAsync();
        await vm.StartOrPauseCommand.ExecuteAsync(null);
        clock.Advance(TimeSpan.FromMinutes(3));
        vm.RefreshVisualTick();

        await vm.SelectPresetAsync("45");
        Assert.True(vm.IsRunning);
        Assert.Equal("22:00", vm.TimeRemainingText);
        Assert.Equal("Next focus: 45m", vm.FeedbackText);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class InMemoryTimerStore : IFocusTimerStore
    {
        public bool FailSave { get; set; }

        public int SaveCount { get; private set; }

        public FocusTimerSnapshot? Saved { get; private set; }

        public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new FocusTimerLoadResult(Saved));

        public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (FailSave)
            {
                throw new IOException("Simulated write failure");
            }

            SaveCount++;
            Saved = snapshot;
            return Task.CompletedTask;
        }
    }

    private sealed class ControllableTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly List<FakeTimer> _timers = [];
        private DateTimeOffset _utc = start;
        private long _ticks;

        public int ActiveTimerCount => _timers.Count(t => !t.Disposed);

        public override DateTimeOffset GetUtcNow() => _utc;

        public override long GetTimestamp() => _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var t = new FakeTimer(callback, state, _ticks + dueTime.Ticks);
            _timers.Add(t);
            return t;
        }

        public void Advance(TimeSpan delta)
        {
            _utc += delta;
            _ticks += delta.Ticks;
        }

        public void AdvanceAndFireTimers(TimeSpan delta)
        {
            Advance(delta);
            foreach (var t in _timers.ToArray())
            {
                if (!t.Disposed && !t.Fired && _ticks >= t.DueTick)
                {
                    t.Fire();
                }
            }
        }

        private sealed class FakeTimer(TimerCallback callback, object? state, long dueTick) : ITimer
        {
            public long DueTick { get; private set; } = dueTick;

            public bool Fired { get; private set; }

            public bool Disposed { get; private set; }

            public void Fire()
            {
                Fired = true;
                callback(state);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                DueTick = dueTime.Ticks;
                return !Disposed;
            }

            public void Dispose() => Disposed = true;

            public ValueTask DisposeAsync()
            {
                Disposed = true;
                return ValueTask.CompletedTask;
            }
        }
    }
}
