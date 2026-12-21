using CommunityToolkit.Mvvm.ComponentModel;
using Moxi.Core.Configuration;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Manages General settings bound to the single authoritative <see cref="MoxiSettingsService"/>.
/// Discrete toggles save immediately; continuous slider adjustments are debounced to avoid disk churn.
/// </summary>
public sealed partial class GeneralSettingsViewModel : ObservableObject, IDisposable
{
    private readonly MoxiSettingsService _settingsService;
    private readonly Action<Action> _uiDispatch;
    private readonly TimeSpan _debounceDelay;
    private readonly object _debounceSync = new();

    private CancellationTokenSource? _debounceCts;
    private bool _applyingFromService;
    private bool _disposed;

    [ObservableProperty]
    private bool _hoverToExpand = true;

    [ObservableProperty]
    private int _hoverDelayMs = MoxiSettings.DefaultHoverDelayMs;

    [ObservableProperty]
    private int _collapseDelayMs = MoxiSettings.DefaultCollapseDelayMs;

    [ObservableProperty]
    private bool _respectReducedMotion = true;

    [ObservableProperty]
    private string _calendarFirstDayOfWeek = "System";

    [ObservableProperty]
    private bool _calendarShowWeekNumbers;

    [ObservableProperty]
    private string? _saveError;

    public GeneralSettingsViewModel(
        MoxiSettingsService settingsService,
        TimeSpan? debounceDelay = null,
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(settingsService);
        _settingsService = settingsService;
        _debounceDelay = debounceDelay ?? TimeSpan.FromMilliseconds(250);
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;

        ApplySnapshot(_settingsService.Current);
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public bool HasSaveError => !string.IsNullOrEmpty(SaveError);

    public bool IsFirstDaySystem
    {
        get => CalendarFirstDayOfWeek == "System";
        set
        {
            if (value)
            {
                CalendarFirstDayOfWeek = "System";
            }
        }
    }

    public bool IsFirstDayMonday
    {
        get => CalendarFirstDayOfWeek == "Monday";
        set
        {
            if (value)
            {
                CalendarFirstDayOfWeek = "Monday";
            }
        }
    }

    public bool IsFirstDaySunday
    {
        get => CalendarFirstDayOfWeek == "Sunday";
        set
        {
            if (value)
            {
                CalendarFirstDayOfWeek = "Sunday";
            }
        }
    }

    public string HoverDelayText => $"{HoverDelayMs} ms";

    public string CollapseDelayText => $"{CollapseDelayMs} ms";

    partial void OnSaveErrorChanged(string? value) => OnPropertyChanged(nameof(HasSaveError));

    partial void OnHoverToExpandChanged(bool value)
    {
        if (!_applyingFromService)
        {
            _ = PersistAsync(s => s with { HoverToExpand = value });
        }
    }

    partial void OnHoverDelayMsChanged(int value)
    {
        OnPropertyChanged(nameof(HoverDelayText));
        if (!_applyingFromService)
        {
            ScheduleDebouncedPersist();
        }
    }

    partial void OnCollapseDelayMsChanged(int value)
    {
        OnPropertyChanged(nameof(CollapseDelayText));
        if (!_applyingFromService)
        {
            ScheduleDebouncedPersist();
        }
    }

    partial void OnRespectReducedMotionChanged(bool value)
    {
        if (!_applyingFromService)
        {
            _ = PersistAsync(s => s with { RespectReducedMotion = value });
        }
    }

    partial void OnCalendarFirstDayOfWeekChanged(string value)
    {
        OnPropertyChanged(nameof(IsFirstDaySystem));
        OnPropertyChanged(nameof(IsFirstDayMonday));
        OnPropertyChanged(nameof(IsFirstDaySunday));
        if (!_applyingFromService)
        {
            _ = PersistAsync(s => s with { CalendarFirstDayOfWeek = SettingsValidator.NormalizeCalendarFirstDay(value) });
        }
    }

    partial void OnCalendarShowWeekNumbersChanged(bool value)
    {
        if (!_applyingFromService)
        {
            _ = PersistAsync(s => s with { CalendarShowWeekNumbers = value });
        }
    }

    public async Task FlushPendingAsync()
    {
        CancelDebounce();
        var hover = HoverDelayMs;
        var collapse = CollapseDelayMs;
        await PersistAsync(s => s with { HoverDelayMs = hover, CollapseDelayMs = collapse }).ConfigureAwait(false);
    }

    private void ScheduleDebouncedPersist()
    {
        CancellationToken token;
        lock (_debounceSync)
        {
            if (_disposed)
            {
                return;
            }

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            token = _debounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_debounceDelay, token).ConfigureAwait(false);
                if (!token.IsCancellationRequested)
                {
                    await PersistAsync(s => s with
                    {
                        HoverDelayMs = HoverDelayMs,
                        CollapseDelayMs = CollapseDelayMs,
                    }).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Replaced by newer slider adjustment or disposal.
            }
        }, token);
    }

    private async Task PersistAsync(Func<MoxiSettings, MoxiSettings> updater)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await _settingsService.UpdateAsync(updater).ConfigureAwait(false);
            _uiDispatch(() => SaveError = null);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            var authoritative = _settingsService.Current;
            _uiDispatch(() =>
            {
                ApplySnapshot(authoritative);
                SaveError = "Could not save settings. Your previous values were restored.";
            });
        }
    }

    private void OnSettingsChanged(object? sender, MoxiSettings settings)
    {
        _uiDispatch(() =>
        {
            if (!_disposed)
            {
                ApplySnapshot(settings);
            }
        });
    }

    private void ApplySnapshot(MoxiSettings settings)
    {
        _applyingFromService = true;
        try
        {
            HoverToExpand = settings.HoverToExpand;
            HoverDelayMs = settings.HoverDelayMs;
            CollapseDelayMs = settings.CollapseDelayMs;
            RespectReducedMotion = settings.RespectReducedMotion;
            CalendarFirstDayOfWeek = SettingsValidator.NormalizeCalendarFirstDay(settings.CalendarFirstDayOfWeek);
            CalendarShowWeekNumbers = settings.CalendarShowWeekNumbers;
        }
        finally
        {
            _applyingFromService = false;
        }
    }

    private void CancelDebounce()
    {
        lock (_debounceSync)
        {
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelDebounce();
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }

    private static void DefaultUiDispatch(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _ = dispatcher.BeginInvoke(action);
        }
    }
}
