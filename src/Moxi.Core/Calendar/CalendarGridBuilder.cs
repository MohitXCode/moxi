using System.Globalization;

namespace Moxi.Core.Calendar;

/// <summary>
/// Pure, deterministic monthly calendar grid builder producing exactly 6 rows × 7 days (42 cells).
/// Uses <see cref="DateOnly"/> to avoid time-zone and daylight-saving skew, and clamps safely
/// near <see cref="DateOnly.MinValue"/> and <see cref="DateOnly.MaxValue"/>.
/// </summary>
public static class CalendarGridBuilder
{
    public const int TotalCells = 42;
    public const int DaysPerWeek = 7;
    public const int WeeksPerGrid = 6;

    public static CalendarMonthGrid BuildMonth(
        int year,
        int month,
        DateOnly today,
        DateOnly selectedDate,
        CalendarOptions? options = null,
        CultureInfo? culture = null)
    {
        var effectiveCulture = CalendarCultureHelper.CreateGregorianCulture(culture ?? CultureInfo.CurrentCulture);
        var effectiveOptions = options ?? new CalendarOptions();

        var clampedYear = Math.Clamp(year, DateOnly.MinValue.Year, DateOnly.MaxValue.Year);
        var clampedMonth = Math.Clamp(month, 1, 12);
        var firstOfMonth = new DateOnly(clampedYear, clampedMonth, 1);
        var firstDayOfWeek = effectiveOptions.ResolveFirstDayOfWeek(effectiveCulture);

        var leadingDays = ((int)firstOfMonth.DayOfWeek - (int)firstDayOfWeek + DaysPerWeek) % DaysPerWeek;
        var canPrev = firstOfMonth.Year > DateOnly.MinValue.Year || firstOfMonth.Month > 1;
        var canNext = firstOfMonth.Year < DateOnly.MaxValue.Year || firstOfMonth.Month < 12;

        var startDayNumber = firstOfMonth.DayNumber - leadingDays;
        var minDayNumber = DateOnly.MinValue.DayNumber;
        var maxDayNumber = DateOnly.MaxValue.DayNumber;

        var headers = BuildWeekdayHeaders(effectiveCulture, firstDayOfWeek);

        var weeks = new CalendarWeekRow[WeeksPerGrid];
        for (var w = 0; w < WeeksPerGrid; w++)
        {
            var days = new CalendarDayCell[DaysPerWeek];
            for (var d = 0; d < DaysPerWeek; d++)
            {
                var dayNumber = startDayNumber + (w * DaysPerWeek) + d;
                var supported = dayNumber >= minDayNumber && dayNumber <= maxDayNumber;
                var date = supported ? DateOnly.FromDayNumber(dayNumber) : firstOfMonth;
                var isWeekend = supported && date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;

                days[d] = new CalendarDayCell(
                    date,
                    IsCurrentMonth: supported && date.Year == clampedYear && date.Month == clampedMonth,
                    IsToday: supported && date == today,
                    IsSelected: supported && date == selectedDate,
                    IsWeekend: isWeekend,
                    IsSupported: supported);
            }

            // ISO-8601 week policy: use the row's Thursday (middle day of the displayed week row)
            // when available, else first supported day in the row.
            var anchorDate = days[3].IsSupported
                ? days[3].Date
                : days.FirstOrDefault(static c => c.IsSupported)?.Date ?? firstOfMonth;
            var isoWeek = ISOWeek.GetWeekOfYear(anchorDate.ToDateTime(TimeOnly.MinValue));

            weeks[w] = new CalendarWeekRow(isoWeek, days);
        }

        var monthTitle = firstOfMonth.ToString("MMMM yyyy", effectiveCulture);
        return new CalendarMonthGrid(clampedYear, clampedMonth, monthTitle, headers, weeks, canPrev, canNext);
    }

    private static string[] BuildWeekdayHeaders(CultureInfo culture, DayOfWeek firstDayOfWeek)
    {
        var shortest = new string[DaysPerWeek];
        var dtf = culture.DateTimeFormat;
        for (var i = 0; i < DaysPerWeek; i++)
        {
            var dow = (DayOfWeek)(((int)firstDayOfWeek + i) % DaysPerWeek);
            shortest[i] = dtf.GetShortestDayName(dow);
        }

        if (shortest.Distinct(StringComparer.Ordinal).Count() == DaysPerWeek)
        {
            return shortest;
        }

        // Some locales (e.g. en-US, de-DE, fr-FR) return colliding 1-letter shortest names under ICU.
        // Fall back to grapheme-safe 2-element prefixes of the abbreviated weekday names.
        var compact = new string[DaysPerWeek];
        for (var i = 0; i < DaysPerWeek; i++)
        {
            var dow = (DayOfWeek)(((int)firstDayOfWeek + i) % DaysPerWeek);
            compact[i] = TakeTextElements(dtf.GetAbbreviatedDayName(dow), 2);
        }

        if (compact.Distinct(StringComparer.Ordinal).Count() == DaysPerWeek)
        {
            return compact;
        }

        var fullAbbrev = new string[DaysPerWeek];
        for (var i = 0; i < DaysPerWeek; i++)
        {
            var dow = (DayOfWeek)(((int)firstDayOfWeek + i) % DaysPerWeek);
            fullAbbrev[i] = dtf.GetAbbreviatedDayName(dow);
        }

        return fullAbbrev;
    }

    private static string TakeTextElements(string value, int maxElements)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var info = new StringInfo(value);
        return info.LengthInTextElements <= maxElements
            ? value
            : info.SubstringByTextElements(0, maxElements);
    }
}
