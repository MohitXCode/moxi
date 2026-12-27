using System.Globalization;
using Moxi.Core.Calendar;
using Xunit;

namespace Moxi.UnitTests;

public sealed class CalendarGridBuilderTests
{
    [Fact]
    public void BuildMonth_AlwaysReturns42Cells_WithExactTodayAndSelectionFlags()
    {
        var today = new DateOnly(2026, 12, 21);
        var grid = CalendarGridBuilder.BuildMonth(
            2026,
            12,
            today,
            today,
            new CalendarOptions { FirstDayPreference = CalendarFirstDayPreference.Monday, ShowWeekNumbers = true },
            CultureInfo.InvariantCulture);

        Assert.Equal(6, grid.Weeks.Count);
        Assert.Equal(42, grid.Weeks.Sum(w => w.Days.Count));
        Assert.Equal(["Mo", "Tu", "We", "Th", "Fr", "Sa", "Su"], grid.WeekdayHeaders);
        Assert.Equal(new DateOnly(2026, 11, 30), grid.Weeks[0].Days[0].Date);
        Assert.False(grid.Weeks[0].Days[0].IsCurrentMonth);
        Assert.Contains(grid.Weeks.SelectMany(w => w.Days), c => c.Date == today && c.IsToday && c.IsSelected);
        Assert.Equal(52, grid.Weeks[3].IsoWeekNumber);
    }

    [Theory]
    [InlineData(2024, true)]  // Divisible by 4
    [InlineData(2025, false)] // Non-leap
    [InlineData(1900, false)] // Century exception
    [InlineData(2000, true)]  // 400-year leap rule
    [InlineData(2100, false)] // Century exception
    public void BuildMonth_HandlesLeapYearAndCenturyRules(int year, bool isLeap)
    {
        var grid = CalendarGridBuilder.BuildMonth(year, 2, new DateOnly(year, 2, 1), new DateOnly(year, 2, 1), null, CultureInfo.InvariantCulture);
        var febDays = grid.Weeks.SelectMany(w => w.Days).Where(d => d.IsCurrentMonth).ToArray();
        Assert.Equal(isLeap ? 29 : 28, febDays.Length);
        Assert.Equal(isLeap, febDays.Any(d => d.Date.Day == 29));
    }

    [Fact]
    public void BuildMonth_SupportsSundayFirst_AndMinMaxDateBoundaries()
    {
        var sunday = CalendarGridBuilder.BuildMonth(
            2026,
            12,
            new DateOnly(2026, 12, 21),
            new DateOnly(2026, 12, 21),
            new CalendarOptions { FirstDayPreference = CalendarFirstDayPreference.Sunday },
            CultureInfo.InvariantCulture);
        Assert.Equal("Su", sunday.WeekdayHeaders[0]);

        var min = CalendarGridBuilder.BuildMonth(1, 1, DateOnly.MinValue, DateOnly.MinValue, null, CultureInfo.InvariantCulture);
        Assert.False(min.CanNavigatePrevious);
        Assert.True(min.CanNavigateNext);
        Assert.Equal(42, min.Weeks.Sum(w => w.Days.Count));

        var max = CalendarGridBuilder.BuildMonth(9999, 12, DateOnly.MaxValue, DateOnly.MaxValue, null, CultureInfo.InvariantCulture);
        Assert.True(max.CanNavigatePrevious);
        Assert.False(max.CanNavigateNext);
        Assert.Equal(42, max.Weeks.Sum(w => w.Days.Count));
    }

    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Tomorrow")]
    [InlineData(-1, "Yesterday")]
    [InlineData(5, "In 5 days")]
    [InlineData(-12, "12 days ago")]
    public void CalendarRelativeDateFormatter_FormatsCalendarDayOffsets(int offsetDays, string expected)
    {
        var today = new DateOnly(2026, 12, 21);
        Assert.Equal(expected, CalendarRelativeDateFormatter.Format(today.AddDays(offsetDays), today));
    }

    [Theory]
    [InlineData("en-US")]
    [InlineData("en-GB")]
    [InlineData("en-IN")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    [InlineData("es-ES")]
    [InlineData("pt-BR")]
    [InlineData("it-IT")]
    [InlineData("hi-IN")]
    [InlineData("ja-JP")]
    [InlineData("zh-CN")]
    [InlineData("ko-KR")]
    [InlineData("ar-SA")]
    [InlineData("he-IL")]
    public void BuildMonth_HandlesRegionalCulturesAndGregorianConsistency(string cultureName)
    {
        var culture = CultureInfo.GetCultureInfo(cultureName);
        var today = new DateOnly(2026, 12, 21);
        var grid = CalendarGridBuilder.BuildMonth(2026, 12, today, today, null, culture);

        Assert.Equal(7, grid.WeekdayHeaders.Count);
        Assert.All(grid.WeekdayHeaders, h => Assert.False(string.IsNullOrWhiteSpace(h)));
        Assert.Equal(7, grid.WeekdayHeaders.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("2026", grid.MonthTitle, StringComparison.Ordinal);

        // Ensure min/max dates never throw even for cultures whose default calendar is UmAlQura or Japanese.
        var minGrid = CalendarGridBuilder.BuildMonth(1, 1, DateOnly.MinValue, DateOnly.MinValue, null, culture);
        Assert.Equal(42, minGrid.Weeks.Sum(w => w.Days.Count));
        var formatted = CalendarRelativeDateFormatter.FormatFullDate(today, culture);
        Assert.Contains("2026", formatted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(2023, 1, CalendarFirstDayPreference.Monday, 0, 52)] // Jan 1, 2023 is Sunday -> ISO week 52 of 2022 (row Dec 26..Jan 1, Thu Dec 29)
    [InlineData(2020, 12, CalendarFirstDayPreference.Monday, 4, 53)] // Dec 31, 2020 is Thursday -> ISO week 53
    [InlineData(2025, 12, CalendarFirstDayPreference.Monday, 4, 1)] // Dec 29..Jan 4 (Thu Jan 1, 2026) -> ISO week 1
    [InlineData(2020, 12, CalendarFirstDayPreference.Sunday, 4, 53)] // Sunday-first: Dec 27..Jan 2 (Thu Dec 31) -> ISO week 53
    public void BuildMonth_ComputesIsoWeekNumbersAcrossYearBoundariesAndWeek53(
        int year,
        int month,
        CalendarFirstDayPreference firstDay,
        int rowIndex,
        int expectedIsoWeek)
    {
        var grid = CalendarGridBuilder.BuildMonth(
            year,
            month,
            new DateOnly(year, month, 1),
            new DateOnly(year, month, 1),
            new CalendarOptions { FirstDayPreference = firstDay, ShowWeekNumbers = true },
            CultureInfo.InvariantCulture);

        Assert.Equal(expectedIsoWeek, grid.Weeks[rowIndex].IsoWeekNumber);
    }
}
