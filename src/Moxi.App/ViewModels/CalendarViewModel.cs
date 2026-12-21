using System.Globalization;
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
    private readonly ISettingsStore _settingsStore;
    private readonly CultureInfo _culture;

    private DateOnly _today;
    private int _displayYear;
    private int _displayMonth;
    private DateOnly _selectedDate;
    private CalendarOptions _options = new();
    private MoxiSettings _settings = new();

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

    public CalendarViewModel(
        ISettingsStore settingsStore,
        TimeProvider? timeProvider = null,
        CultureInfo? culture = null)
    {
        _settingsStore = settingsStore;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _culture = culture ?? CultureInfo.CurrentCulture;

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

    public bool IsViewingToday => _selectedDate == _today && _displayYear == _today.Year && _displayMonth == _today.Month;

    public void ApplySettings(MoxiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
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

        if (_displayMonth == 1)
        {
            _displayYear--;
            _displayMonth = 12;
        }
        else
        {
            _displayMonth--;
        }

        RebuildGrid();
    }

    [RelayCommand]
    public void NextMonth()
    {
        if (!CanNavigateNext)
        {
            return;
        }

        if (_displayMonth == 12)
        {
            _displayYear++;
            _displayMonth = 1;
        }
        else
        {
            _displayMonth++;
        }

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
    private void TogglePreferences() => IsPreferencesOpen = !IsPreferencesOpen;

    [RelayCommand]
    public async Task SetFirstDayPreferenceAsync(string? value)
    {
        var pref = CalendarOptions.ParsePreference(value);
        FirstDayPreference = pref;
        _options = _options with { FirstDayPreference = pref };
        RebuildGrid();

        var latest = await _settingsStore.LoadAsync();
        _settings = latest with { CalendarFirstDayOfWeek = pref.ToString() };
        await _settingsStore.SaveAsync(_settings);
    }

    [RelayCommand]
    public async Task ToggleWeekNumbersAsync()
    {
        var next = !ShowWeekNumbers;
        ShowWeekNumbers = next;
        _options = _options with { ShowWeekNumbers = next };
        RebuildGrid();

        var latest = await _settingsStore.LoadAsync();
        _settings = latest with { CalendarShowWeekNumbers = next };
        await _settingsStore.SaveAsync(_settings);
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
