#if DEBUG
using Moxi.App.ViewModels;
using Moxi.Core.Timer;

namespace Moxi.App.Preview;

/// <summary>
/// Isolated Debug-only in-memory Focus Timer store using strictly synthetic data.
/// Compiled out of Release builds so no preview state ever ships in production.
/// </summary>
public sealed class PreviewFocusTimerStore : IFocusTimerStore
{
    private FocusTimerSnapshot? _snapshot;

    public Task<FocusTimerLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new FocusTimerLoadResult(_snapshot));

    public Task SaveAsync(FocusTimerSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        _snapshot = snapshot;
        return Task.CompletedTask;
    }

    public static void SeedScenario(FocusTimerEngine engine, TimerViewModel vm, string scenario)
    {
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(DateTime.Now);
        switch (scenario.Trim().ToLowerInvariant())
        {
            case "idle":
                engine.Restore(new FocusTimerSnapshot
                {
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 3,
                        TodayMinutes = 75,
                        TotalSessions = 14,
                        TotalMinutes = 350,
                        CompletedInCycle = 2,
                    },
                });
                break;

            case "running":
                engine.Restore(new FocusTimerSnapshot
                {
                    Phase = FocusPhase.Focus,
                    State = FocusTimerState.Running,
                    DurationTicks = TimeSpan.FromMinutes(25).Ticks,
                    RemainingTicks = TimeSpan.FromMinutes(17).Add(TimeSpan.FromSeconds(42)).Ticks,
                    EndsAtUtc = now + TimeSpan.FromMinutes(17) + TimeSpan.FromSeconds(42),
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 2,
                        TodayMinutes = 50,
                        TotalSessions = 10,
                        TotalMinutes = 250,
                        CompletedInCycle = 2,
                    },
                });
                break;

            case "paused":
                engine.Restore(new FocusTimerSnapshot
                {
                    Phase = FocusPhase.Focus,
                    State = FocusTimerState.Paused,
                    DurationTicks = TimeSpan.FromMinutes(25).Ticks,
                    RemainingTicks = TimeSpan.FromMinutes(12).Add(TimeSpan.FromSeconds(15)).Ticks,
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 1,
                        TodayMinutes = 25,
                        TotalSessions = 5,
                        TotalMinutes = 125,
                        CompletedInCycle = 1,
                    },
                });
                break;

            case "short-break":
                engine.Restore(new FocusTimerSnapshot
                {
                    Phase = FocusPhase.ShortBreak,
                    State = FocusTimerState.Running,
                    DurationTicks = TimeSpan.FromMinutes(5).Ticks,
                    RemainingTicks = TimeSpan.FromMinutes(3).Add(TimeSpan.FromSeconds(28)).Ticks,
                    EndsAtUtc = now + TimeSpan.FromMinutes(3) + TimeSpan.FromSeconds(28),
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 1,
                        TodayMinutes = 25,
                        CompletedInCycle = 1,
                    },
                });
                break;

            case "long-break":
                engine.Restore(new FocusTimerSnapshot
                {
                    Phase = FocusPhase.LongBreak,
                    State = FocusTimerState.Running,
                    DurationTicks = TimeSpan.FromMinutes(15).Ticks,
                    RemainingTicks = TimeSpan.FromMinutes(11).Add(TimeSpan.FromSeconds(05)).Ticks,
                    EndsAtUtc = now + TimeSpan.FromMinutes(11) + TimeSpan.FromSeconds(05),
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 4,
                        TodayMinutes = 100,
                        TotalSessions = 4,
                        TotalMinutes = 100,
                        CompletedInCycle = 0,
                    },
                });
                break;

            case "custom":
                vm.IsCustomDialogOpen = true;
                vm.CustomMinutesInput = "40";
                break;

            case "preferences":
                vm.ToggleSettingsCommand.Execute(null);
                break;

            case "next-focus":
                engine.Restore(new FocusTimerSnapshot
                {
                    Phase = FocusPhase.Focus,
                    State = FocusTimerState.Running,
                    DurationTicks = TimeSpan.FromMinutes(25).Ticks,
                    RemainingTicks = TimeSpan.FromMinutes(19).Add(TimeSpan.FromSeconds(12)).Ticks,
                    EndsAtUtc = now + TimeSpan.FromMinutes(19) + TimeSpan.FromSeconds(12),
                    Options = new FocusTimerOptions { FocusMinutes = 45 },
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 2,
                        TodayMinutes = 50,
                        CompletedInCycle = 2,
                    },
                });
                vm.ShowFeedback("Next focus: 45m");
                break;

            case "completed":
                engine.Restore(new FocusTimerSnapshot
                {
                    Phase = FocusPhase.Focus,
                    State = FocusTimerState.Completed,
                    DurationTicks = TimeSpan.FromMinutes(25).Ticks,
                    RemainingTicks = 0,
                    Stats = new FocusSessionStats
                    {
                        TodayDateKey = today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                        TodaySessions = 3,
                        TodayMinutes = 75,
                        TotalSessions = 12,
                        TotalMinutes = 300,
                        CompletedInCycle = 3,
                    },
                });
                break;
        }

        vm.SyncFromEngine();
    }
}
#endif
