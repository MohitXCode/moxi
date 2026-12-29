using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Configuration;
using Moxi.Core.Motion;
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
    Monitor,
}

/// <summary>
/// View model driving the Moxi notch shell state, live clock presentation, and user preferences.
/// </summary>
public sealed partial class NotchViewModel : ObservableObject
{
    private readonly IPlatformWindowService _windowService;
    private readonly MoxiSettingsService _settingsService;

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
        MoxiSettingsService settingsService,
        MediaViewModel mediaViewModel,
        ClipboardViewModel clipboardViewModel,
        ShelfViewModel shelfViewModel,
        NotesViewModel notesViewModel,
        TimerViewModel timerViewModel,
        CalendarViewModel calendarViewModel,
        SystemMonitorViewModel monitorViewModel)
    {
        StateMachine = stateMachine;
        _windowService = windowService;
        _settingsService = settingsService;
        Media = mediaViewModel;
        Clipboard = clipboardViewModel;
        Shelf = shelfViewModel;
        Notes = notesViewModel;
        Timer = timerViewModel;
        Calendar = calendarViewModel;
        Monitor = monitorViewModel;

        _settingsService.SettingsChanged += (_, settings) =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is { HasShutdownStarted: true } or { HasShutdownFinished: true })
            {
                return;
            }

            void Apply()
            {
                var latest = _settingsService.IsLoaded ? _settingsService.Current : settings;
                HoverToExpand = latest.HoverToExpand;
                Calendar.ApplySettings(latest);
                OnPropertyChanged(nameof(HoverDelayMs));
                OnPropertyChanged(nameof(CollapseDelayMs));
                OnPropertyChanged(nameof(ReduceMotion));
                OnPropertyChanged(nameof(MotionMode));
                OnPropertyChanged(nameof(EffectiveMotionMode));
                OnPropertyChanged(nameof(CollapsedWidth));
                OnPropertyChanged(nameof(CollapsedHeight));
                OnPropertyChanged(nameof(CollapsedCornerRadius));
                OnPropertyChanged(nameof(ExpandedCornerRadius));
                OnPropertyChanged(nameof(ShowCollapsedMediaTitle));
            }

            if (dispatcher is null || dispatcher.CheckAccess())
            {
                Apply();
            }
            else
            {
                _ = dispatcher.BeginInvoke(Apply);
            }
        };

        StateMachine.StateChanged += (_, state) =>
        {
            CurrentState = state;
            IsPinned = state == NotchState.Pinned;
        };

        _windowService.ReducedMotionChanged += (_, _) =>
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is { HasShutdownStarted: true } or { HasShutdownFinished: true })
            {
                return;
            }

            void Notify()
            {
                OnPropertyChanged(nameof(ReduceMotion));
                OnPropertyChanged(nameof(EffectiveMotionMode));
            }

            if (dispatcher is null || dispatcher.CheckAccess())
            {
                Notify();
            }
            else
            {
                _ = dispatcher.BeginInvoke(Notify);
            }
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

    public SystemMonitorViewModel Monitor { get; }

    public bool ReduceMotion => EffectiveMotionMode == Core.Motion.MotionMode.Off;

    public string MotionMode => _settingsService.Current.Appearance.MotionMode;

    public Core.Motion.MotionMode EffectiveMotionMode =>
        MotionTokens.ResolveMode(
            _settingsService.Current.Appearance.MotionMode,
            _settingsService.Current.RespectReducedMotion,
            _windowService.ShouldReduceMotion());

    public double CollapsedWidth => _settingsService.Current.Appearance.CollapsedWidth;

    public double CollapsedHeight => _settingsService.Current.Appearance.CollapsedHeight;

    public double CollapsedCornerRadius => _settingsService.Current.Appearance.CollapsedCornerRadius;

    public double ExpandedCornerRadius => _settingsService.Current.Appearance.ExpandedCornerRadius;

    public bool ShowCollapsedMediaTitle => _settingsService.Current.Appearance.ShowCollapsedMediaTitle;

    public CollapsedPresentationSpec ResolveCollapsedPresentation(double maxDisplayWidth) =>
        CollapsedPresentationPolicy.Resolve(new CollapsedPresentationInput(
            BaseCollapsedWidth: CollapsedWidth,
            MaxDisplayWidth: maxDisplayWidth,
            HasActiveMedia: Media.HasActiveMedia,
            IsMediaPlaying: Media.IsPlaying,
            ShowMediaTitle: ShowCollapsedMediaTitle,
            MediaTitle: Media.Title,
            HasActiveTimer: Timer.IsActiveForCollapsed,
            IsTimerRunning: Timer.IsRunning,
            IsTimerBreak: Timer.Phase != Core.Timer.FocusPhase.Focus));

    public HomePresentationSpec ResolveHomePresentation() =>
        HomePresentationPolicy.Resolve(
            hasActiveMedia: Media.HasActiveMedia,
            hasActiveTimer: Timer.IsActiveForCollapsed,
            widgets: CurrentSettings.Widgets);

    public int HoverDelayMs => _settingsService.Current.HoverDelayMs;

    public int CollapseDelayMs => _settingsService.Current.CollapseDelayMs;

    public MoxiSettings CurrentSettings => _settingsService.Current;

    public async Task LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        var loaded = await _settingsService.EnsureLoadedAsync(cancellationToken);
        HoverToExpand = loaded.HoverToExpand;
        Calendar.ApplySettings(loaded);
        OnPropertyChanged(nameof(HoverDelayMs));
        OnPropertyChanged(nameof(CollapseDelayMs));
        OnPropertyChanged(nameof(ReduceMotion));
        OnPropertyChanged(nameof(MotionMode));
        OnPropertyChanged(nameof(EffectiveMotionMode));
        OnPropertyChanged(nameof(CollapsedWidth));
        OnPropertyChanged(nameof(CollapsedHeight));
        OnPropertyChanged(nameof(CollapsedCornerRadius));
        OnPropertyChanged(nameof(ExpandedCornerRadius));
        OnPropertyChanged(nameof(ShowCollapsedMediaTitle));
    }

    public async Task SetHoverToExpandAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var previous = HoverToExpand;
        HoverToExpand = enabled;
        try
        {
            await _settingsService.UpdateAsync(
                s => s with { HoverToExpand = enabled },
                cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            HoverToExpand = previous;
            throw;
        }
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
