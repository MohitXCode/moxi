using System.Globalization;
using Moxi.App.ViewModels;
using Moxi.Core.Calendar;
using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class CalendarViewModelTests
{
    [Fact]
    public async Task Navigation_JumpToToday_MidnightRollover_AndPreferencesPersist()
    {
        var clock = new FakeCalendarTimeProvider(new DateTimeOffset(2026, 12, 31, 23, 55, 0, TimeSpan.Zero));
        var store = new InMemorySettingsStore();
        var vm = new CalendarViewModel(store, clock, CultureInfo.InvariantCulture);

        Assert.Equal(new DateOnly(2026, 12, 31), vm.Today);
        Assert.Equal("Today", vm.RelativeDateText);

        // Next month crosses year boundary cleanly.
        vm.NextMonth();
        Assert.Equal(2027, vm.DisplayYear);
        Assert.Equal(1, vm.DisplayMonth);

        vm.PreviousMonth();
        Assert.Equal(2026, vm.DisplayYear);
        Assert.Equal(12, vm.DisplayMonth);

        // Midnight rollover while viewing today follows the new day.
        clock.Advance(TimeSpan.FromMinutes(10));
        vm.SyncToday();
        Assert.Equal(new DateOnly(2027, 1, 1), vm.Today);
        Assert.Equal(new DateOnly(2027, 1, 1), vm.SelectedDate);

        // Selecting an adjacent-month date switches month and keeps selection across midnight.
        vm.MoveSelectionDays(5);
        Assert.Equal(new DateOnly(2027, 1, 6), vm.SelectedDate);
        Assert.Equal("In 5 days", vm.RelativeDateText);

        clock.Advance(TimeSpan.FromDays(1));
        vm.SyncToday();
        Assert.Equal(new DateOnly(2027, 1, 6), vm.SelectedDate);
        Assert.Equal("In 4 days", vm.RelativeDateText);

        // Jump to today returns directly to current day.
        vm.JumpToToday();
        Assert.True(vm.IsViewingToday);

        // Preferences persist without overwriting unrelated settings.
        await vm.SetFirstDayPreferenceAsync("Sunday");
        await vm.ToggleWeekNumbersAsync();
        Assert.Equal(CalendarFirstDayPreference.Sunday, vm.FirstDayPreference);
        Assert.True(vm.ShowWeekNumbers);
        Assert.Equal("Sunday", store.Current.CalendarFirstDayOfWeek);
        Assert.True(store.Current.CalendarShowWeekNumbers);
        Assert.True(store.Current.HoverToExpand);
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public MoxiSettings Current { get; private set; } = new() { HoverToExpand = true };

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            Current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeCalendarTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _utc = start;

        public override DateTimeOffset GetUtcNow() => _utc;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public void Advance(TimeSpan delta) => _utc += delta;
    }
}
