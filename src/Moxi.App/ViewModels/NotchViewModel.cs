using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;
using Moxi.Core.Notch;
using Moxi.Core.Platform;

namespace Moxi.App.ViewModels;

/// <summary>
/// Active widget tab inside the expanded Moxi notch.
/// </summary>
public enum NotchTab
{
    Home,
    Media,
    Clipboard,
    Shelf,
    Notes,
    Timer,
    Calendar,
}

/// <summary>
/// View model driving the Moxi notch shell state, live clock presentation, and user preferences.
/// </summary>
public sealed partial class NotchViewModel : ObservableObject
{
    private readonly IPlatformWindowService _windowService;
    private readonly ISettingsStore _settingsStore;

    [ObservableProperty]
    private NotchState _currentState = NotchState.Collapsed;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    private bool _hoverToExpand = true;

    [ObservableProperty]
    private string _compactTimeText = string.Empty;

    [ObservableProperty]
    private string _heroTimeText = string.Empty;

    [ObservableProperty]
    private string _dateText = string.Empty;

    [ObservableProperty]
    private string _shortcutHintText = "Ctrl+Alt+Space";

    [ObservableProperty]
    private NotchTab _activeTab = NotchTab.Home;

    public NotchViewModel(
        NotchStateMachine stateMachine,
        IPlatformWindowService windowService,
        ISettingsStore settingsStore,
        MediaViewModel mediaViewModel,
        ClipboardViewModel clipboardViewModel,
        ShelfViewModel shelfViewModel,
        NotesViewModel notesViewModel,
        TimerViewModel timerViewModel,
        CalendarViewModel calendarViewModel)
    {
        StateMachine = stateMachine;
        _windowService = windowService;
        _settingsStore = settingsStore;
        Media = mediaViewModel;
        Clipboard = clipboardViewModel;
        Shelf = shelfViewModel;
        Notes = notesViewModel;
        Timer = timerViewModel;
        Calendar = calendarViewModel;

        StateMachine.StateChanged += (_, state) =>
        {
            CurrentState = state;
            IsPinned = state == NotchState.Pinned;
        };

        UpdateClock(DateTime.Now);
    }

    public NotchStateMachine StateMachine { get; }

    public MediaViewModel Media { get; }

    public ClipboardViewModel Clipboard { get; }

    public ShelfViewModel Shelf { get; }

    public NotesViewModel Notes { get; }

    public TimerViewModel Timer { get; }

    public CalendarViewModel Calendar { get; }

    public bool ReduceMotion => _windowService.ShouldReduceMotion();

    public MoxiSettings CurrentSettings { get; private set; } = new();

    public async Task LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        CurrentSettings = await _settingsStore.LoadAsync(cancellationToken);
        HoverToExpand = CurrentSettings.HoverToExpand;
        Calendar.ApplySettings(CurrentSettings);
    }

    public async Task SetHoverToExpandAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        HoverToExpand = enabled;
        CurrentSettings = CurrentSettings with { HoverToExpand = enabled };
        await _settingsStore.SaveAsync(CurrentSettings, cancellationToken);
    }

    public void UpdateClock(DateTime now)
    {
        CompactTimeText = now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        HeroTimeText = now.ToString("HH:mm", System.Globalization.CultureInfo.CurrentCulture);
        DateText = now.ToString("dddd, MMMM d", System.Globalization.CultureInfo.CurrentCulture);
        Calendar.SyncToday();
    }

    [RelayCommand]
    private void ToggleExpand() => StateMachine.ToggleExpand();

    [RelayCommand]
    private void TogglePin() => StateMachine.TogglePin();

    [RelayCommand]
    private void Escape() => StateMachine.HandleEscape();
}
