using System.Globalization;

namespace Moxi.Core.Calendar;

/// <summary>
/// User preference for the first day of the calendar week.
/// </summary>
public enum CalendarFirstDayPreference
{
    System,
    Monday,
    Sunday,
}

/// <summary>
/// Offline display preferences for the Calendar widget.
/// </summary>
public sealed record CalendarOptions
{
    public CalendarFirstDayPreference FirstDayPreference { get; init; } = CalendarFirstDayPreference.System;

    public bool ShowWeekNumbers { get; init; }

    public DayOfWeek ResolveFirstDayOfWeek(CultureInfo? culture = null) => FirstDayPreference switch
    {
        CalendarFirstDayPreference.Monday => DayOfWeek.Monday,
        CalendarFirstDayPreference.Sunday => DayOfWeek.Sunday,
        _ => (culture ?? CultureInfo.CurrentCulture).DateTimeFormat.FirstDayOfWeek,
    };

    public static CalendarFirstDayPreference ParsePreference(string? value) => value?.Trim() switch
    {
        "Monday" => CalendarFirstDayPreference.Monday,
        "Sunday" => CalendarFirstDayPreference.Sunday,
        _ => CalendarFirstDayPreference.System,
    };
}

/// <summary>
/// Immutable single day cell inside a 6×7 monthly calendar grid.
/// </summary>
public sealed record CalendarDayCell(
    DateOnly Date,
    bool IsCurrentMonth,
    bool IsToday,
    bool IsSelected,
    bool IsWeekend,
    bool IsSupported)
{
    public string DayNumberText => Date.Day.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// Immutable week row containing 7 day cells and an optional ISO-8601 week number.
/// Per ISO-8601, the week number is computed from the Thursday inside the displayed row
/// (even in Sunday-first layouts) for deterministic cross-region consistency.
/// </summary>
public sealed record CalendarWeekRow(
    int IsoWeekNumber,
    IReadOnlyList<CalendarDayCell> Days);

/// <summary>
/// Immutable 42-cell (6 weeks × 7 days) monthly calendar snapshot.
/// </summary>
public sealed record CalendarMonthGrid(
    int Year,
    int Month,
    string MonthTitle,
    IReadOnlyList<string> WeekdayHeaders,
    IReadOnlyList<CalendarWeekRow> Weeks,
    bool CanNavigatePrevious,
    bool CanNavigateNext);

/// <summary>
/// Formats human-readable calendar-day distances using local <see cref="DateOnly"/> values
/// (immune to 24-hour elapsed-time DST bugs).
/// </summary>
public static class CalendarRelativeDateFormatter
{
    public static string Format(DateOnly date, DateOnly today)
    {
        var days = date.DayNumber - today.DayNumber;
        return days switch
        {
            0 => "Today",
            1 => "Tomorrow",
            -1 => "Yesterday",
            > 1 => $"In {days} days",
            _ => $"{Math.Abs(days)} days ago",
        };
    }

    public static string FormatFullDate(DateOnly date, CultureInfo? culture = null) =>
        date.ToString("D", CalendarCultureHelper.CreateGregorianCulture(culture ?? CultureInfo.CurrentCulture));
}

/// <summary>
/// Normalizes cultures whose default calendar is non-Gregorian (e.g., UmAlQura or Japanese)
/// so Gregorian grid cells, month titles, and full dates stay consistent across all date ranges.
/// </summary>
public static class CalendarCultureHelper
{
    public static CultureInfo CreateGregorianCulture(CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(culture);
        if (culture.Calendar is GregorianCalendar)
        {
            return culture;
        }

        var clone = (CultureInfo)culture.Clone();
        var gregorian = clone.OptionalCalendars.OfType<GregorianCalendar>().FirstOrDefault()
            ?? new GregorianCalendar();
        clone.DateTimeFormat.Calendar = gregorian;
        return clone;
    }
}
