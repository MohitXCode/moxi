using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Calendar;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels;

/// <summary>
/// View model driving Moxi's offline monthly Calendar widget.
/// Reuses the existing application clock tick for midnight rollover (no extra timer).
/// </summary>
public sealed partial class CalendarViewModel : ObservableObject
{
    private readonly TimeProvider _timeProvider;
    private readonly MoxiSettingsService _settingsService;
    private readonly CultureInfo _culture;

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
    private IReadOnlyList<CalendarWeekRow> _weeks = [];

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
        RebuildGrid();
    }

    public DateOnly Today => _today;

    public DateOnly SelectedDate => _selectedDate;

    public int DisplayYear => _displayYear;

    public int DisplayMonth => _displayMonth;

    public bool IsRightToLeft => _culture.TextInfo.IsRightToLeft;

    public bool HasPreferencesError => !string.IsNullOrEmpty(PreferencesError);

    public bool IsViewingToday => _selectedDate == _today && _displayYear == _today.Year && _displayMonth == _today.Month;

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
    public void SelectDay(CalendarDayCell? cell)
    {
        if (cell is null || !cell.IsSupported)
        {
            return;
        }

        _selectedDate = cell.Date;
        if (cell.Date.Year != _displayYear || cell.Date.Month != _displayMonth)
        {
            _displayYear = cell.Date.Year;
            _displayMonth = cell.Date.Month;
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
        WeekdayHeaders = grid.WeekdayHeaders;
        Weeks = grid.Weeks;
        CanNavigatePrevious = grid.CanNavigatePrevious;
        CanNavigateNext = grid.CanNavigateNext;
        SelectedDateText = CalendarRelativeDateFormatter.FormatFullDate(_selectedDate, _culture);
        RelativeDateText = CalendarRelativeDateFormatter.Format(_selectedDate, _today);
    }
}
