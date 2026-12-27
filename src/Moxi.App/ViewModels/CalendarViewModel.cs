using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Calendar;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels;

/// <summary>
/// Reusable observable day cell inside the fixed 6×7 calendar grid so month navigation
/// and selection updates mutate cell properties in place without tearing down WPF visual trees.
/// </summary>
public sealed partial class CalendarDayCellItem : ObservableObject
{
    private static readonly string[] DayStrings =
    [
        string.Empty,
        "1", "2", "3", "4", "5", "6", "7", "8", "9", "10",
        "11", "12", "13", "14", "15", "16", "17", "18", "19", "20",
        "21", "22", "23", "24", "25", "26", "27", "28", "29", "30", "31",
    ];

    private bool _hasInitialized;

    [ObservableProperty]
    private DateOnly _date;

    [ObservableProperty]
    private string _dayNumberText = string.Empty;

    [ObservableProperty]
    private string _accessibleName = string.Empty;

    [ObservableProperty]
    private string _accessibleStatus = string.Empty;

    [ObservableProperty]
    private bool _isCurrentMonth;

    [ObservableProperty]
    private bool _isToday;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isWeekend;

    [ObservableProperty]
    private bool _isSupported;

    public void UpdateFrom(CalendarDayCell cell, CultureInfo culture, int displayYear = 0, int displayMonth = 0)
    {
        if (!cell.IsSupported)
        {
            if (!_hasInitialized || IsSupported || !string.IsNullOrEmpty(DayNumberText))
            {
                Date = cell.Date;
                DayNumberText = string.Empty;
                AccessibleName = "Unavailable";
            }
        }
        else if (!_hasInitialized || !IsSupported || Date != cell.Date || string.IsNullOrEmpty(DayNumberText))
        {
            Date = cell.Date;
            var day = cell.Date.Day;
            DayNumberText = (uint)day < (uint)DayStrings.Length
                ? DayStrings[day]
                : day.ToString(CultureInfo.InvariantCulture);
            AccessibleName = cell.Date.ToString("D", culture);
        }
        else if (string.IsNullOrEmpty(AccessibleName))
        {
            AccessibleName = cell.Date.ToString("D", culture);
        }

        _hasInitialized = true;
        IsCurrentMonth = cell.IsCurrentMonth;
        IsToday = cell.IsToday;
        IsSelected = cell.IsSelected;
        IsWeekend = cell.IsWeekend;
        IsSupported = cell.IsSupported;
        AccessibleStatus = BuildAccessibleStatus(cell, displayYear, displayMonth);
    }

    private static string BuildAccessibleStatus(CalendarDayCell cell, int displayYear, int displayMonth)
    {
        if (!cell.IsSupported)
        {
            return "Unavailable";
        }

        if (cell.IsToday && cell.IsSelected)
        {
            return "Today, Selected";
        }

        if (cell.IsToday)
        {
            return "Today";
        }

        if (cell.IsSelected)
        {
            return cell.IsCurrentMonth ? "Selected" : $"{GetAdjacentLabel(cell.Date, displayYear, displayMonth)}, Selected";
        }

        return cell.IsCurrentMonth ? string.Empty : GetAdjacentLabel(cell.Date, displayYear, displayMonth);
    }

    private static string GetAdjacentLabel(DateOnly date, int displayYear, int displayMonth)
    {
        if (displayYear <= 0 || displayMonth <= 0)
        {
            return "Adjacent month";
        }

        return (date.Year < displayYear || (date.Year == displayYear && date.Month < displayMonth))
            ? "Previous month"
            : "Next month";
    }
}

/// <summary>
/// Reusable observable week row containing a fixed 7-element <see cref="Days"/> array.
/// </summary>
public sealed partial class CalendarWeekRowItem : ObservableObject
{
    public CalendarWeekRowItem()
    {
        Days = new CalendarDayCellItem[CalendarGridBuilder.DaysPerWeek];
        for (var i = 0; i < Days.Length; i++)
        {
            Days[i] = new CalendarDayCellItem();
        }
    }

    [ObservableProperty]
    private int _isoWeekNumber;

    public CalendarDayCellItem[] Days { get; }
}

/// <summary>
/// View model driving Moxi's offline monthly Calendar widget.
/// Reuses the existing application clock tick for midnight rollover (no extra timer).
/// </summary>
public sealed partial class CalendarViewModel : ObservableObject
{
    private readonly TimeProvider _timeProvider;
    private readonly MoxiSettingsService _settingsService;
    private readonly CultureInfo _culture;
    private readonly CalendarWeekRowItem[] _weeks;

    private DateOnly _today;
    private int _displayYear;
    private int _displayMonth;
    private DateOnly _selectedDate;
    private CalendarOptions _options = new();

    [ObservableProperty]
    private string _monthTitle = string.Empty;

    [ObservableProperty]
    private IReadOnlyList<string> _weekdayHeaders = [];

    [ObservableProperty]
    private bool _canNavigatePrevious = true;

    [ObservableProperty]
    private bool _canNavigateNext = true;

    [ObservableProperty]
    private bool _showWeekNumbers;

    [ObservableProperty]
    private CalendarFirstDayPreference _firstDayPreference = CalendarFirstDayPreference.System;

    [ObservableProperty]
    private string _selectedDateText = string.Empty;

    [ObservableProperty]
    private string _relativeDateText = string.Empty;

    [ObservableProperty]
    private bool _isPreferencesOpen;

    [ObservableProperty]
    private string? _preferencesError;

    public CalendarViewModel(
        MoxiSettingsService settingsService,
        TimeProvider? timeProvider = null,
        CultureInfo? culture = null)
    {
        _settingsService = settingsService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _culture = CalendarCultureHelper.CreateGregorianCulture(culture ?? CultureInfo.CurrentCulture);

        _today = GetLocalToday();
        _selectedDate = _today;
        _displayYear = _today.Year;
        _displayMonth = _today.Month;
        _weeks = new CalendarWeekRowItem[CalendarGridBuilder.WeeksPerGrid];
        for (var i = 0; i < _weeks.Length; i++)
        {
            _weeks[i] = new CalendarWeekRowItem();
        }

        RebuildGrid();
    }

    public IReadOnlyList<CalendarWeekRowItem> Weeks => _weeks;

    public DateOnly Today => _today;

    public DateOnly SelectedDate => _selectedDate;

    public int DisplayYear => _displayYear;

    public int DisplayMonth => _displayMonth;

    public bool IsRightToLeft => _culture.TextInfo.IsRightToLeft;

    public bool HasPreferencesError => !string.IsNullOrEmpty(PreferencesError);

    public bool IsViewingToday => _selectedDate == _today && _displayYear == _today.Year && _displayMonth == _today.Month;

    public bool IsSystemFirstDay => FirstDayPreference == CalendarFirstDayPreference.System;

    public bool IsMondayFirstDay => FirstDayPreference == CalendarFirstDayPreference.Monday;

    public bool IsSundayFirstDay => FirstDayPreference == CalendarFirstDayPreference.Sunday;

    partial void OnFirstDayPreferenceChanged(CalendarFirstDayPreference value)
    {
        OnPropertyChanged(nameof(IsSystemFirstDay));
        OnPropertyChanged(nameof(IsMondayFirstDay));
        OnPropertyChanged(nameof(IsSundayFirstDay));
    }

    partial void OnPreferencesErrorChanged(string? value) => OnPropertyChanged(nameof(HasPreferencesError));

    public void ApplySettings(MoxiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _options = new CalendarOptions
        {
            FirstDayPreference = CalendarOptions.ParsePreference(settings.CalendarFirstDayOfWeek),
            ShowWeekNumbers = settings.CalendarShowWeekNumbers,
        };
        FirstDayPreference = _options.FirstDayPreference;
        ShowWeekNumbers = _options.ShowWeekNumbers;
        RebuildGrid();
    }

    /// <summary>
    /// Updates <see cref="Today"/> on midnight rollover, sleep/resume, or time-zone change.
    /// Follows the new date only if the user was viewing today; otherwise preserves their selection.
    /// </summary>
    public void SyncToday()
    {
        var current = GetLocalToday();
        if (current == _today)
        {
            return;
        }

        var wasViewingToday = IsViewingToday;
        _today = current;
        if (wasViewingToday)
        {
            _selectedDate = current;
            _displayYear = current.Year;
            _displayMonth = current.Month;
        }

        RebuildGrid();
    }

    [RelayCommand]
    public void PreviousMonth()
    {
        if (!CanNavigatePrevious)
        {
            return;
        }

        var year = _displayMonth == 1 ? _displayYear - 1 : _displayYear;
        var month = _displayMonth == 1 ? 12 : _displayMonth - 1;
        NavigateToMonth(year, month);
    }

    [RelayCommand]
    public void NextMonth()
    {
        if (!CanNavigateNext)
        {
            return;
        }

        var year = _displayMonth == 12 ? _displayYear + 1 : _displayYear;
        var month = _displayMonth == 12 ? 1 : _displayMonth + 1;
        NavigateToMonth(year, month);
    }

    private void NavigateToMonth(int year, int month)
    {
        var clampedYear = Math.Clamp(year, DateOnly.MinValue.Year, DateOnly.MaxValue.Year);
        var clampedMonth = Math.Clamp(month, 1, 12);
        var maxDay = DateTime.DaysInMonth(clampedYear, clampedMonth);
        var clampedDay = Math.Min(_selectedDate.Day, maxDay);

        _displayYear = clampedYear;
        _displayMonth = clampedMonth;
        _selectedDate = new DateOnly(clampedYear, clampedMonth, clampedDay);
        RebuildGrid();
    }

    [RelayCommand]
    public void JumpToToday()
    {
        _today = GetLocalToday();
        _selectedDate = _today;
        _displayYear = _today.Year;
        _displayMonth = _today.Month;
        RebuildGrid();
    }

    [RelayCommand]
    public void SelectDay(object? cell)
    {
        DateOnly date;
        bool isSupported;
        if (cell is CalendarDayCellItem item)
        {
            date = item.Date;
            isSupported = item.IsSupported;
        }
        else if (cell is CalendarDayCell recordCell)
        {
            date = recordCell.Date;
            isSupported = recordCell.IsSupported;
        }
        else
        {
            return;
        }

        if (!isSupported)
        {
            return;
        }

        _selectedDate = date;
        if (date.Year != _displayYear || date.Month != _displayMonth)
        {
            _displayYear = date.Year;
            _displayMonth = date.Month;
        }

        RebuildGrid();
    }

    public void MoveSelectionDays(int deltaDays)
    {
        var targetNumber = Math.Clamp(
            _selectedDate.DayNumber + deltaDays,
            DateOnly.MinValue.DayNumber,
            DateOnly.MaxValue.DayNumber);
        var next = DateOnly.FromDayNumber(targetNumber);
        _selectedDate = next;
        _displayYear = next.Year;
        _displayMonth = next.Month;
        RebuildGrid();
    }

    public void SetDisplayDate(int year, int month, DateOnly selectedDate)
    {
        _displayYear = Math.Clamp(year, DateOnly.MinValue.Year, DateOnly.MaxValue.Year);
        _displayMonth = Math.Clamp(month, 1, 12);
        _selectedDate = selectedDate;
        RebuildGrid();
    }

    [RelayCommand]
    private void TogglePreferences()
    {
        IsPreferencesOpen = !IsPreferencesOpen;
        if (!IsPreferencesOpen)
        {
            PreferencesError = null;
        }
    }

    [RelayCommand]
    public async Task SetFirstDayPreferenceAsync(string? value)
    {
        var pref = CalendarOptions.ParsePreference(value);
        var previous = _options;
        ApplyLocalOptions(_options with { FirstDayPreference = pref });
        PreferencesError = null;

        try
        {
            var saved = await _settingsService.UpdateAsync(
                s => s with { CalendarFirstDayOfWeek = pref.ToString() });
            ApplySettings(saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ApplyLocalOptions(previous);
            PreferencesError = "Could not save preferences. Try again.";
        }
    }

    [RelayCommand]
    public async Task ToggleWeekNumbersAsync()
    {
        var next = !ShowWeekNumbers;
        var previous = _options;
        ApplyLocalOptions(_options with { ShowWeekNumbers = next });
        PreferencesError = null;

        try
        {
            var saved = await _settingsService.UpdateAsync(
                s => s with { CalendarShowWeekNumbers = next });
            ApplySettings(saved);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            ApplyLocalOptions(previous);
            PreferencesError = "Could not save preferences. Try again.";
        }
    }

    private void ApplyLocalOptions(CalendarOptions options)
    {
        _options = options;
        FirstDayPreference = options.FirstDayPreference;
        ShowWeekNumbers = options.ShowWeekNumbers;
        RebuildGrid();
    }

    private DateOnly GetLocalToday() => DateOnly.FromDateTime(_timeProvider.GetLocalNow().DateTime);

    private void RebuildGrid()
    {
        var grid = CalendarGridBuilder.BuildMonth(
            _displayYear,
            _displayMonth,
            _today,
            _selectedDate,
            _options,
            _culture);

        MonthTitle = grid.MonthTitle;
        if (!WeekdayHeadersEqual(WeekdayHeaders, grid.WeekdayHeaders))
        {
            WeekdayHeaders = grid.WeekdayHeaders;
        }

        for (var w = 0; w < _weeks.Length && w < grid.Weeks.Count; w++)
        {
            var srcWeek = grid.Weeks[w];
            var dstWeek = _weeks[w];
            dstWeek.IsoWeekNumber = srcWeek.IsoWeekNumber;
            for (var d = 0; d < dstWeek.Days.Length && d < srcWeek.Days.Count; d++)
            {
                dstWeek.Days[d].UpdateFrom(srcWeek.Days[d], _culture, _displayYear, _displayMonth);
            }
        }

        CanNavigatePrevious = grid.CanNavigatePrevious;
        CanNavigateNext = grid.CanNavigateNext;
        SelectedDateText = CalendarRelativeDateFormatter.FormatFullDate(_selectedDate, _culture);
        RelativeDateText = CalendarRelativeDateFormatter.Format(_selectedDate, _today);
    }

    private static bool WeekdayHeadersEqual(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
