using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using Moxi.App.Controls;
using Moxi.App.Services;
using Moxi.App.ViewModels;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Notch;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class AccessibilityTests
{
    [Fact]
    public void ThemeService_ApplyHighContrastBrushes_MapsNotchAndSettingsToSystemColors()
    {
        var dict = new ResourceDictionary();
        ThemeService.ApplyHighContrastBrushes(dict);

        Assert.Equal(SystemColors.WindowColor, ((SolidColorBrush)dict["MoxiBackgroundBrush"]).Color);
        Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)dict["MoxiPrimaryTextBrush"]).Color);
        Assert.Equal(SystemColors.HighlightColor, ((SolidColorBrush)dict["MoxiAccentBrush"]).Color);
        Assert.Equal(SystemColors.ControlColor, ((SolidColorBrush)dict["MoxiAccentSubtleBrush"]).Color);
        Assert.Equal(SystemColors.WindowColor, ((SolidColorBrush)dict["SettingsWindowBgBrush"]).Color);
        Assert.Equal(SystemColors.WindowTextColor, ((SolidColorBrush)dict["SettingsPrimaryTextBrush"]).Color);
        Assert.Equal(SystemColors.HighlightColor, ((SolidColorBrush)dict["SettingsAccentBrush"]).Color);
        Assert.Equal(SystemColors.GrayTextColor, ((SolidColorBrush)dict["SettingsMutedTextBrush"]).Color);
    }

    [Fact]
    public void ClipboardViewModel_SelectedEntry_PreservesSelectionStability_AndUpdatesIsSelectedFlag()
    {
        var svc = new FakeClipboardService();
        using var vm = new ClipboardViewModel(svc, new ClipboardHistory());
        vm.EnableCommand.Execute(null);
        svc.Emit("one");
        svc.Emit("two");

        // Selection remains on "one" (now at index 1) when "two" is inserted at index 0.
        Assert.False(vm.Entries[0].IsSelected);
        Assert.True(vm.Entries[1].IsSelected);

        vm.MoveSelection(-1);
        Assert.True(vm.Entries[0].IsSelected);
        Assert.False(vm.Entries[1].IsSelected);

        vm.DisableAndEraseCommand.Execute(null);
        Assert.Empty(vm.Entries);
        Assert.Null(vm.SelectedEntry);
    }

    [Fact]
    public async Task CalendarViewModel_KeyboardNavigation_UpdatesAccessibleNamesAcrossCultures()
    {
        var store = new InMemorySettingsStore();
        using var settings = new MoxiSettingsService(store);
        await settings.LoadAsync();
        var frCulture = new CultureInfo("fr-FR");
        var vm = new CalendarViewModel(settings, culture: frCulture);

        var initialDate = vm.SelectedDate;
        vm.MoveSelectionDays(1);
        Assert.Equal(initialDate.AddDays(1), vm.SelectedDate);

        var selectedCell = vm.Weeks
            .SelectMany(w => w.Days)
            .First(c => c.IsSelected);
        Assert.Equal(vm.SelectedDate.ToString("D", frCulture), selectedCell.AccessibleName);
    }

    [Fact]
    public void SeekTrackGrid_ExposesSliderRangeValuePeer_AndRejectsUnavailableSeek()
    {
        RunOnSta(() =>
        {
            var mediaSvc = new FakeMediaService();
            using var vm = new MediaViewModel(mediaSvc);
            vm.InitializeAsync().GetAwaiter().GetResult();
            vm.ApplySnapshot(mediaSvc.CurrentSnapshot);

            var track = new SeekTrackGrid { DataContext = vm, Focusable = true };
            AutomationProperties.SetName(track, "Playback progress");
            var host = new Window { Width = 300, Height = 60, ShowInTaskbar = false, Left = -3000, Top = 0, Content = track };
            host.Show();
            try
            {
                host.UpdateLayout();
                var peer = UIElementAutomationPeer.CreatePeerForElement(track);
                Assert.Equal(AutomationControlType.Slider, peer.GetAutomationControlType());
                Assert.Equal("Playback progress", peer.GetName());
                Assert.True(peer.IsKeyboardFocusable());
                Assert.Contains("/", peer.GetItemStatus(), StringComparison.Ordinal);

                var range = Assert.IsAssignableFrom<IRangeValueProvider>(peer.GetPattern(PatternInterface.RangeValue));
                Assert.False(range.IsReadOnly);
                Assert.Equal(0.0, range.Minimum);
                Assert.Equal(100.0, range.Maximum);

                range.SetValue(50.0);
                Assert.Equal(1, mediaSvc.SeekCalls);

                mediaSvc.EmitUnsupportedSeek();
                Assert.True(range.IsReadOnly);
                Assert.Throws<ElementNotEnabledException>(() => range.SetValue(25.0));
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public async Task CalendarViewModel_SelectDay_WithCalendarDayCellItem_ActivatesTargetDateAndAdjacentMonth()
    {
        var store = new InMemorySettingsStore();
        using var settings = new MoxiSettingsService(store);
        await settings.LoadAsync();
        var vm = new CalendarViewModel(settings, culture: CultureInfo.InvariantCulture);
        vm.SetDisplayDate(2026, 12, new DateOnly(2026, 12, 15));

        var differentCell = vm.Weeks
            .SelectMany(w => w.Days)
            .First(c => c.IsSupported && c.Date == new DateOnly(2026, 12, 20));
        vm.SelectDayCommand.Execute(differentCell);
        Assert.Equal(new DateOnly(2026, 12, 20), vm.SelectedDate);

        var adjacentJanCell = vm.Weeks
            .SelectMany(w => w.Days)
            .First(c => c.IsSupported && c.Date == new DateOnly(2027, 1, 1));
        vm.SelectDayCommand.Execute(adjacentJanCell);
        Assert.Equal(new DateOnly(2027, 1, 1), vm.SelectedDate);
        Assert.Equal(2027, vm.DisplayYear);
        Assert.Equal(1, vm.DisplayMonth);
    }

    [Fact]
    public void NotchStateMachine_HandleEscape_RespectsInnermostInteractionAndCollapses()
    {
        var sm = new NotchStateMachine();
        sm.RequestExpand();
        Assert.True(sm.IsExpandedOrExpanding);

        sm.HandleEscape();
        Assert.False(sm.IsExpandedOrExpanding);
    }

    private static void RunOnSta(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }

    private sealed class FakeClipboardService : IClipboardService
    {
        public event EventHandler<ClipboardCapture>? TextCaptured;
        public bool IsMonitoring { get; private set; }
        public bool IsPaused { get; private set; }
        public bool StartMonitoring() { IsMonitoring = true; return true; }
        public void StopMonitoring() { IsMonitoring = false; IsPaused = false; }
        public void SetPaused(bool paused) => IsPaused = paused;
        public void CancelPendingCaptures() { }
        public void ClearSuppressionState() { }
        public bool TrySetText(string text) => true;
        public void Emit(string text) => TextCaptured?.Invoke(this, new ClipboardCapture(text, DateTimeOffset.UtcNow, false, true));
        public void Dispose() { }
    }

    private sealed class FakeMediaService : IMediaSessionService
    {
        public event EventHandler<MediaSessionSnapshot>? SnapshotChanged;
        public event EventHandler<IReadOnlyList<MediaSessionSummary>>? SessionsChanged;
        public int SeekCalls { get; private set; }

        public MediaSessionSnapshot CurrentSnapshot { get; private set; } = new(
            "s1",
            MediaPlaybackState.Playing,
            new MediaTrack("Song", "Artist", "Player", null, null, TimeSpan.FromSeconds(200), TimeSpan.FromSeconds(40), DateTimeOffset.UtcNow),
            new MediaCapabilities(true, true, true, true));

        public IReadOnlyList<MediaSessionSummary> AvailableSessions { get; } =
            [new MediaSessionSummary("s1", "Player", MediaPlaybackState.Playing, true)];

        public void EmitUnsupportedSeek()
        {
            CurrentSnapshot = new MediaSessionSnapshot(
                "s1",
                MediaPlaybackState.Playing,
                CurrentSnapshot.Track,
                new MediaCapabilities(true, true, true, false));
            SnapshotChanged?.Invoke(this, CurrentSnapshot);
        }

        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task TogglePlayPauseAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipNextAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SkipPreviousAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
        {
            SeekCalls++;
            return Task.CompletedTask;
        }
        public Task SelectSessionAsync(string sessionId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { _ = SessionsChanged; }
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        private MoxiSettings _current = new();
        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(_current);
        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            _current = settings;
            return Task.CompletedTask;
        }
    }
}
