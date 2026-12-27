using System.Globalization;
using System.IO;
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
        using var settingsService = new MoxiSettingsService(store);
        await settingsService.LoadAsync();
        var vm = new CalendarViewModel(settingsService, clock, CultureInfo.InvariantCulture);

        Assert.Equal(new DateOnly(2026, 12, 31), vm.Today);
        Assert.Equal("Today", vm.RelativeDateText);

        // Next month crosses year boundary cleanly and updates selected date.
        vm.NextMonth();
        Assert.Equal(2027, vm.DisplayYear);
        Assert.Equal(1, vm.DisplayMonth);
        Assert.Equal(new DateOnly(2027, 1, 31), vm.SelectedDate);

        // Keyboard navigation continues from the newly selected date in January 2027.
        vm.MoveSelectionDays(1);
        Assert.Equal(new DateOnly(2027, 2, 1), vm.SelectedDate);
        Assert.Equal(2027, vm.DisplayYear);
        Assert.Equal(2, vm.DisplayMonth);

        vm.PreviousMonth();
        Assert.Equal(2027, vm.DisplayYear);
        Assert.Equal(1, vm.DisplayMonth);
        Assert.Equal(new DateOnly(2027, 1, 1), vm.SelectedDate);

        // Jump to today returns directly to Dec 31, 2026.
        vm.JumpToToday();
        Assert.True(vm.IsViewingToday);

        // Midnight rollover while viewing today follows the new day.
        clock.Advance(TimeSpan.FromMinutes(10));
        vm.SyncToday();
        Assert.Equal(new DateOnly(2027, 1, 1), vm.Today);
        Assert.Equal(new DateOnly(2027, 1, 1), vm.SelectedDate);

        // Selecting a future date keeps selection across midnight.
        vm.MoveSelectionDays(5);
        Assert.Equal(new DateOnly(2027, 1, 6), vm.SelectedDate);
        Assert.Equal("In 5 days", vm.RelativeDateText);

        clock.Advance(TimeSpan.FromDays(1));
        vm.SyncToday();
        Assert.Equal(new DateOnly(2027, 1, 6), vm.SelectedDate);
        Assert.Equal("In 4 days", vm.RelativeDateText);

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

    [Theory]
    [InlineData(2025, 28)]
    [InlineData(2024, 29)]
    public void MonthNavigation_ClampsJan31ToFebruaryEnd(int year, int expectedFebDay)
    {
        var clock = new FakeCalendarTimeProvider(new DateTimeOffset(year, 1, 31, 12, 0, 0, TimeSpan.Zero));
        using var settingsService = new MoxiSettingsService(new InMemorySettingsStore());
        var vm = new CalendarViewModel(settingsService, clock, CultureInfo.InvariantCulture);

        vm.NextMonth();
        Assert.Equal(year, vm.DisplayYear);
        Assert.Equal(2, vm.DisplayMonth);
        Assert.Equal(new DateOnly(year, 2, expectedFebDay), vm.SelectedDate);
    }

    [Fact]
    public async Task SharedSettingsService_PreservesConcurrentUpdatesAcrossRestart_AndHandlesFailureRetry()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"moxi-settings-{Guid.NewGuid():N}");
        var path = Path.Combine(tempDir, "settings.json");
        try
        {
            var fileStore = new JsonSettingsStore(path);
            using var service = new MoxiSettingsService(fileStore);
            await service.LoadAsync();
            var calendarVm = new CalendarViewModel(service, null, CultureInfo.InvariantCulture);

            // Enable week numbers, then update HoverToExpand, then change first day of week.
            await calendarVm.ToggleWeekNumbersAsync();
            await service.UpdateAsync(s => s with { HoverToExpand = false });
            await calendarVm.SetFirstDayPreferenceAsync("Monday");

            // Simulate rapid concurrent updates from different widgets.
            await Task.WhenAll(
                service.UpdateAsync(s => s with { CheckForUpdates = true }),
                service.UpdateAsync(s => s with { RespectReducedMotion = false }),
                calendarVm.ToggleWeekNumbersAsync());

            // Simulate restart with fresh store instance reading from disk.
            using var restartedService = new MoxiSettingsService(new JsonSettingsStore(path));
            var reloaded = await restartedService.LoadAsync();
            Assert.False(reloaded.HoverToExpand);
            Assert.Equal("Monday", reloaded.CalendarFirstDayOfWeek);
            Assert.False(reloaded.CalendarShowWeekNumbers);
            Assert.True(reloaded.CheckForUpdates);
            Assert.False(reloaded.RespectReducedMotion);

            // Failed persistence reverts UI state and exposes error; retry succeeds.
            var flakyStore = new FlakySettingsStore { FailNextSave = true };
            using var flakyService = new MoxiSettingsService(flakyStore);
            await flakyService.LoadAsync();
            var flakyVm = new CalendarViewModel(flakyService, null, CultureInfo.InvariantCulture);

            await flakyVm.ToggleWeekNumbersAsync();
            Assert.False(flakyVm.ShowWeekNumbers);
            Assert.True(flakyVm.HasPreferencesError);

            flakyStore.FailNextSave = false;
            await flakyVm.ToggleWeekNumbersAsync();
            Assert.True(flakyVm.ShowWeekNumbers);
            Assert.False(flakyVm.HasPreferencesError);
            Assert.True(flakyStore.Current.CalendarShowWeekNumbers);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void NotchNavigationCatalog_ExposesPrimaryAndOverflowWidgetsCleanly()
    {
        var overflow = NotchNavigationCatalog.GetOverflowItems();
        Assert.Equal([NotchTab.Clipboard, NotchTab.Shelf, NotchTab.Calendar, NotchTab.Monitor], overflow.Select(i => i.Tab));
        Assert.True(NotchNavigationCatalog.IsOverflow(NotchTab.Calendar));
        Assert.False(NotchNavigationCatalog.IsOverflow(NotchTab.Notes));
        Assert.True(NotchNavigationCatalog.SuppressesAutoMediaSwitch(NotchTab.Calendar));
        Assert.False(NotchNavigationCatalog.SuppressesAutoMediaSwitch(NotchTab.Home));
    }

    [Fact]
    public async Task CalendarViewModel_ReusesGridRowAndCellInstances_AndWeekdayHeadersAcrossMonthNavigation()
    {
        var clock = new FakeCalendarTimeProvider(new DateTimeOffset(2026, 5, 15, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemorySettingsStore();
        using var settingsService = new MoxiSettingsService(store);
        await settingsService.LoadAsync();
        var vm = new CalendarViewModel(settingsService, clock, CultureInfo.InvariantCulture);

        var initialWeeks = vm.Weeks;
        var initialFirstRow = vm.Weeks[0];
        var initialCell = vm.Weeks[2].Days[3];
        var initialHeaders = vm.WeekdayHeaders;

        vm.NextMonth();
        Assert.Same(initialWeeks, vm.Weeks);
        Assert.Same(initialFirstRow, vm.Weeks[0]);
        Assert.Same(initialCell, vm.Weeks[2].Days[3]);
        Assert.Same(initialHeaders, vm.WeekdayHeaders);
        Assert.Equal("June 2026", vm.MonthTitle);

        vm.SelectDay(vm.Weeks[1].Days[2]);
        Assert.Same(initialWeeks, vm.Weeks);
        Assert.Same(initialCell, vm.Weeks[2].Days[3]);
        Assert.True(vm.Weeks[1].Days[2].IsSelected);

        vm.PreviousMonth();
        Assert.Same(initialWeeks, vm.Weeks);
        Assert.Same(initialHeaders, vm.WeekdayHeaders);
        Assert.Equal("May 2026", vm.MonthTitle);
    }

    [Fact]
    public async Task CalendarViewModel_UnsupportedMinBoundaryCells_RemainDisabled_AndAccessibleNamesMatchCulture()
    {
        var clock = new FakeCalendarTimeProvider(new DateTimeOffset(2026, 5, 15, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemorySettingsStore();
        using var settingsService = new MoxiSettingsService(store);
        await settingsService.LoadAsync();
        var deCulture = new CultureInfo("de-DE");
        var vm = new CalendarViewModel(settingsService, clock, deCulture);

        vm.SetDisplayDate(1, 1, new DateOnly(1, 1, 1));
        Assert.False(vm.CanNavigatePrevious);

        vm.SetDisplayDate(9999, 12, new DateOnly(9999, 12, 31));
        Assert.False(vm.CanNavigateNext);
        var trailingUnsupported = vm.Weeks[5].Days[6];
        Assert.False(trailingUnsupported.IsSupported);
        vm.SelectDay(trailingUnsupported);
        Assert.Equal(new DateOnly(9999, 12, 31), vm.SelectedDate);

        var supportedCell = vm.Weeks[0].Days.First(c => c.IsSupported);
        Assert.Equal(supportedCell.Date.ToString("D", deCulture), supportedCell.AccessibleName);
    }

    [Fact]
    public async Task CalendarViewModel_AccessibleStatus_RtlFlag_AndBoundaryClampingWorkCorrectly()
    {
        var clock = new FakeCalendarTimeProvider(new DateTimeOffset(2024, 3, 31, 12, 0, 0, TimeSpan.Zero));
        var store = new InMemorySettingsStore();
        using var settingsService = new MoxiSettingsService(store);
        await settingsService.LoadAsync();

        var arVm = new CalendarViewModel(settingsService, clock, new CultureInfo("ar-SA"));
        Assert.True(arVm.IsRightToLeft);

        var enVm = new CalendarViewModel(settingsService, clock, new CultureInfo("en-US"));
        Assert.False(enVm.IsRightToLeft);

        // Today + Selected on initial open
        var todayCell = enVm.Weeks.SelectMany(w => w.Days).First(c => c.IsToday);
        Assert.Equal("Today, Selected", todayCell.AccessibleStatus);

        // March 31 -> PreviousMonth clamps to Feb 29 in leap year 2024
        enVm.PreviousMonth();
        Assert.Equal(new DateOnly(2024, 2, 29), enVm.SelectedDate);
        Assert.Equal("Selected", enVm.Weeks.SelectMany(w => w.Days).First(c => c.IsSelected).AccessibleStatus);

        // Adjacent month cells report Previous month / Next month
        var prevAdj = enVm.Weeks[0].Days.First(c => !c.IsCurrentMonth);
        var nextAdj = enVm.Weeks[5].Days.Last(c => !c.IsCurrentMonth);
        Assert.Equal("Previous month", prevAdj.AccessibleStatus);
        Assert.Equal("Next month", nextAdj.AccessibleStatus);

        // Min/Max clamping on MoveSelectionDays
        enVm.SetDisplayDate(1, 1, DateOnly.MinValue);
        enVm.MoveSelectionDays(-10);
        Assert.Equal(DateOnly.MinValue, enVm.SelectedDate);

        enVm.SetDisplayDate(9999, 12, DateOnly.MaxValue);
        enVm.MoveSelectionDays(10);
        Assert.Equal(DateOnly.MaxValue, enVm.SelectedDate);
    }

    [Fact]
    public async Task CalendarViewModel_MinAndMaxBoundaryCells_RenderNumeralsAndClearUnsupportedCellsOnReuse()
    {
        var store = new InMemorySettingsStore();
        using var settingsService = new MoxiSettingsService(store);
        await settingsService.LoadAsync();

        // Initialize directly on DateOnly.MinValue (0001-01-01) so cell[1].Date == default(DateOnly)
        var minClock = new FakeCalendarTimeProvider(new DateTimeOffset(1, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var minVm = new CalendarViewModel(settingsService, minClock, CultureInfo.InvariantCulture);

        var leadingUnsupported = minVm.Weeks[0].Days[0];
        var jan1Cell = minVm.Weeks[0].Days[1];
        Assert.False(leadingUnsupported.IsSupported);
        Assert.Equal(string.Empty, leadingUnsupported.DayNumberText);
        Assert.Equal("Unavailable", leadingUnsupported.AccessibleName);

        Assert.True(jan1Cell.IsSupported);
        Assert.Equal(DateOnly.MinValue, jan1Cell.Date);
        Assert.Equal("1", jan1Cell.DayNumberText);
        Assert.Equal(DateOnly.MinValue.ToString("D", CultureInfo.InvariantCulture), jan1Cell.AccessibleName);

        // Navigate away to February 0001 (cell[0] becomes supported Jan 28) and back to January 0001
        minVm.NextMonth();
        Assert.True(leadingUnsupported.IsSupported);
        Assert.Equal("28", leadingUnsupported.DayNumberText);

        minVm.PreviousMonth();
        Assert.False(leadingUnsupported.IsSupported);
        Assert.Equal(string.Empty, leadingUnsupported.DayNumberText);
        Assert.Equal("Unavailable", leadingUnsupported.AccessibleName);
        Assert.Equal("1", jan1Cell.DayNumberText);

        // Max supported date (9999-12-31) renders "31" and trailing unsupported cells are empty
        minVm.SetDisplayDate(9999, 12, DateOnly.MaxValue);
        var dec31Cell = minVm.Weeks[4].Days[5];
        var trailingUnsupported = minVm.Weeks[5].Days[6];
        Assert.True(dec31Cell.IsSupported);
        Assert.Equal("31", dec31Cell.DayNumberText);
        Assert.False(trailingUnsupported.IsSupported);
        Assert.Equal(string.Empty, trailingUnsupported.DayNumberText);
        Assert.Equal("Unavailable", trailingUnsupported.AccessibleName);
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

    private sealed class FlakySettingsStore : ISettingsStore
    {
        public bool FailNextSave { get; set; }

        public MoxiSettings Current { get; private set; } = new();

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailNextSave)
            {
                throw new IOException("Simulated settings write failure.");
            }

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
