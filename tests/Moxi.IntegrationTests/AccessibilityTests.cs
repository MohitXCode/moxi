using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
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

[Collection(WpfStaTestSuite.Name)]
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
        RunSta(() =>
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
        });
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

    [Theory]
    [InlineData("#FFFFFF", "#07080A")]
    [InlineData("#050505", "#07080A")]
    [InlineData("#EF4444", "#07080A")]
    [InlineData("#EC4899", "#07080A")]
    [InlineData("#FACC15", "#07080A")]
    [InlineData("#3B82F6", "#07080A")]
    [InlineData("#22C55E", "#07080A")]
    [InlineData("#7A97FF", "#F5F6FA")]
    public void ThemeService_MoxiAccentInkBrush_MaintainsWcagContrastAcrossCustomAccents(string accentHex, string notchBgHex)
    {
        var dict = new ResourceDictionary();
        ThemeService.ApplyNotchBrushes(
            dict,
            new AppearanceSettings { AccentColorHex = accentHex, NotchBackgroundHex = notchBgHex },
            bgAlpha: 255);

        var accent = ((SolidColorBrush)dict["MoxiAccentBrush"]).Color;
        var ink = ((SolidColorBrush)dict["MoxiAccentInkBrush"]).Color;
        var ratio = ColorContrast.GetContrastRatio((ink.R, ink.G, ink.B), (accent.R, accent.G, accent.B));
        Assert.True(ratio >= ColorContrast.NormalTextAaRatio, $"Expected >= 4.5:1 for accent {accentHex} on {notchBgHex}, got {ratio:F2}:1");

        ThemeService.ApplyHighContrastBrushes(dict);
        Assert.Equal(SystemColors.HighlightTextColor, ((SolidColorBrush)dict["MoxiAccentInkBrush"]).Color);
    }

    [Theory]
    [InlineData("#07080A", "#7A97FF")]
    [InlineData("#F5F6FA", "#3B82F6")]
    [InlineData("#1E293B", "#FACC15")]
    [InlineData("#E2E8F0", "#EF4444")]
    [InlineData("#07080A", "#FFFFFF")]
    [InlineData("#F5F6FA", "#050505")]
    public void ThemeService_AdjacentMonthMutedAndHoverContrast_MeetsWcagNormalTextAa(string notchBgHex, string accentHex)
    {
        var dict = new ResourceDictionary();
        ThemeService.ApplyNotchBrushes(
            dict,
            new AppearanceSettings { NotchBackgroundHex = notchBgHex, AccentColorHex = accentHex },
            bgAlpha: 255);

        var bg = ((SolidColorBrush)dict["MoxiBackgroundBrush"]).Color;
        var muted = ((SolidColorBrush)dict["MoxiMutedTextBrush"]).Color;
        var primary = ((SolidColorBrush)dict["MoxiPrimaryTextBrush"]).Color;
        var hover = ((SolidColorBrush)dict["MoxiHoverSurfaceBrush"]).Color;
        var accentSubtle = ((SolidColorBrush)dict["MoxiAccentSubtleBrush"]).Color;

        // Adjacent-month ordinary date (MoxiMutedTextBrush at Opacity=1.0 on MoxiBackgroundBrush)
        var adjacentRatio = ColorContrast.GetContrastRatio((muted.R, muted.G, muted.B), (bg.R, bg.G, bg.B));
        Assert.True(adjacentRatio >= ColorContrast.NormalTextAaRatio, $"Adjacent contrast {adjacentRatio:F2}:1 < 4.5:1 on {notchBgHex}");

        // Hovered adjacent-month date (MoxiPrimaryTextBrush on composited MoxiHoverSurfaceBrush)
        static (byte R, byte G, byte B) Composite(Color fg, Color backdrop)
        {
            var a = fg.A / 255.0;
            return (
                (byte)Math.Round((fg.R * a) + (backdrop.R * (1 - a))),
                (byte)Math.Round((fg.G * a) + (backdrop.G * (1 - a))),
                (byte)Math.Round((fg.B * a) + (backdrop.B * (1 - a))));
        }

        var hoverBg = Composite(hover, bg);
        var hoverRatio = ColorContrast.GetContrastRatio((primary.R, primary.G, primary.B), hoverBg);
        Assert.True(hoverRatio >= ColorContrast.NormalTextAaRatio, $"Hovered contrast {hoverRatio:F2}:1 < 4.5:1 on {notchBgHex}");

        var selectedBg = Composite(accentSubtle, bg);
        var selectedRatio = ColorContrast.GetContrastRatio((primary.R, primary.G, primary.B), selectedBg);
        Assert.True(selectedRatio >= ColorContrast.NormalTextAaRatio, $"Selected contrast {selectedRatio:F2}:1 < 4.5:1 on {notchBgHex} with {accentHex}");
    }

    [Theory]
    [InlineData("#07080A", "#7A97FF")]
    [InlineData("#F5F6FA", "#3B82F6")]
    [InlineData("#1E293B", "#FACC15")]
    [InlineData("#E2E8F0", "#EF4444")]
    public void ThemeService_SystemMonitorCardSurface_MaintainsWcagNormalTextContrast(string notchBgHex, string accentHex)
    {
        var dict = new ResourceDictionary();
        ThemeService.ApplyNotchBrushes(
            dict,
            new AppearanceSettings { NotchBackgroundHex = notchBgHex, AccentColorHex = accentHex },
            bgAlpha: 255);

        var surface = ((SolidColorBrush)dict["MoxiSecondarySurfaceBrush"]).Color;
        var primary = ((SolidColorBrush)dict["MoxiPrimaryTextBrush"]).Color;
        var secondary = ((SolidColorBrush)dict["MoxiSecondaryTextBrush"]).Color;

        var primaryRatio = ColorContrast.GetContrastRatio((primary.R, primary.G, primary.B), (surface.R, surface.G, surface.B));
        var secondaryRatio = ColorContrast.GetContrastRatio((secondary.R, secondary.G, secondary.B), (surface.R, surface.G, surface.B));

        Assert.True(primaryRatio >= ColorContrast.NormalTextAaRatio, $"Primary contrast {primaryRatio:F2}:1 < 4.5:1 on card {notchBgHex}");
        Assert.True(secondaryRatio >= ColorContrast.NormalTextAaRatio, $"Secondary contrast {secondaryRatio:F2}:1 < 4.5:1 on card {notchBgHex}");

        var track = ((SolidColorBrush)dict["MoxiBackgroundBrush"]).Color;
        var accent = ((SolidColorBrush)dict["MoxiAccentBrush"]).Color;
        var warning = ((SolidColorBrush)dict["MoxiWarningBrush"]).Color;
        var error = ((SolidColorBrush)dict["MoxiErrorBrush"]).Color;
        var accentText = ((SolidColorBrush)dict["MoxiAccentTextBrush"]).Color;

        Assert.True(ColorContrast.GetContrastRatio((accent.R, accent.G, accent.B), (track.R, track.G, track.B)) >= ColorContrast.LargeTextOrUiAaRatio);
        Assert.True(ColorContrast.GetContrastRatio((warning.R, warning.G, warning.B), (track.R, track.G, track.B)) >= ColorContrast.LargeTextOrUiAaRatio);
        Assert.True(ColorContrast.GetContrastRatio((error.R, error.G, error.B), (track.R, track.G, track.B)) >= ColorContrast.LargeTextOrUiAaRatio);
        Assert.True(ColorContrast.GetContrastRatio((accentText.R, accentText.G, accentText.B), (surface.R, surface.G, surface.B)) >= ColorContrast.NormalTextAaRatio);
    }

    [Fact]
    public void SystemMonitorControl_ExposesLiveAccessibleNames_ReadOnlyProgressBars_AndZeroNaNBindingErrors()
    {
        RunOnSta(() =>
        {
            using var vm = new SystemMonitorViewModel(new StubMonitorProvider());
            var control = new SystemMonitorControl { DataContext = vm };
            var host = new Window { Width = 380, Height = 304, ShowInTaskbar = false, Left = -3000, Top = 0, Content = control };
            host.Show();
            try
            {
                vm.ApplySnapshot(new Moxi.Core.Monitoring.SystemMetricsSnapshot(
                    new Moxi.Core.Monitoring.CpuMetric(Moxi.Core.Monitoring.MetricStatus.Available, 96),
                    new Moxi.Core.Monitoring.MemoryMetric(Moxi.Core.Monitoring.MetricStatus.Available, 12UL * 1024 * 1024 * 1024, 16UL * 1024 * 1024 * 1024, 75),
                    new Moxi.Core.Monitoring.NetworkMetric(Moxi.Core.Monitoring.MetricStatus.Available, 4_200_000, 620_000, 1),
                    new Moxi.Core.Monitoring.DiskMetric(Moxi.Core.Monitoring.MetricStatus.Available, 1_850_000, 410_000),
                    new Moxi.Core.Monitoring.BatteryMetric(Moxi.Core.Monitoring.MetricStatus.Available, true, Moxi.Core.Monitoring.BatteryChargeState.Discharging, 15),
                    DateTimeOffset.UtcNow));
                host.UpdateLayout();

                var cpuText = FindDescendant<TextBlock>(control, t => t.Text == "96%");
                Assert.NotNull(cpuText);
                var cpuPeer = UIElementAutomationPeer.CreatePeerForElement(cpuText!);
                Assert.Contains("96%", cpuPeer.GetName(), StringComparison.Ordinal);
                Assert.Contains("Critical", cpuPeer.GetName(), StringComparison.Ordinal);

                var cpuBar = FindDescendant<ProgressBar>(control, p => AutomationProperties.GetName(p) == "CPU usage bar");
                Assert.NotNull(cpuBar);
                Assert.Equal(96.0, cpuBar!.Value);
                var barPeer = UIElementAutomationPeer.CreatePeerForElement(cpuBar);
                Assert.False(barPeer.IsKeyboardFocusable());
                Assert.Equal("Critical", barPeer.GetItemStatus());
                var range = Assert.IsAssignableFrom<IRangeValueProvider>(barPeer.GetPattern(PatternInterface.RangeValue));
                Assert.True(range.IsReadOnly);

                // Non-finite values never propagate NaN into ProgressBar.Value
                vm.ApplySnapshot(new Moxi.Core.Monitoring.SystemMetricsSnapshot(
                    new Moxi.Core.Monitoring.CpuMetric(Moxi.Core.Monitoring.MetricStatus.Available, double.NaN),
                    Moxi.Core.Monitoring.MemoryMetric.Unavailable,
                    Moxi.Core.Monitoring.NetworkMetric.Unavailable,
                    Moxi.Core.Monitoring.DiskMetric.Unavailable,
                    Moxi.Core.Monitoring.BatteryMetric.Absent,
                    DateTimeOffset.UtcNow));
                host.UpdateLayout();
                Assert.Equal(0.0, cpuBar.Value);
                Assert.False(double.IsNaN(cpuBar.Value));
            }
            finally
            {
                host.Close();
            }
        });
    }

    private sealed class StubMonitorProvider : Moxi.Core.Monitoring.ISystemMetricsProvider
    {
        public Moxi.Core.Monitoring.SystemMetricsSnapshot Sample() => Moxi.Core.Monitoring.SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow);
        public void ResetBaselines() { }
        public void Dispose() { }
    }

    [Fact]
    public void CalendarControl_RtlKeyboardNavigation_UiaInvoke_AndControlReloadWorkCleanly()
    {
        RunOnSta(() =>
        {
            var store = new InMemorySettingsStore();
            using var settings = new MoxiSettingsService(store);
            settings.LoadAsync().GetAwaiter().GetResult();

            var arVm = new CalendarViewModel(settings, culture: new CultureInfo("ar-SA"));
            arVm.SetDisplayDate(2026, 12, new DateOnly(2026, 12, 15));
            var control = new CalendarControl { DataContext = arVm };
            var host = new Window { Width = 380, Height = 304, ShowInTaskbar = false, Left = -3000, Top = 0, Content = control };
            host.Show();
            try
            {
                host.UpdateLayout();
                Assert.Equal(FlowDirection.RightToLeft, ((Grid)control.Content).FlowDirection);

                // Focus selected day cell and send Right arrow -> in RTL moves -1 day (Dec 14)
                var selectedBtn = FindDescendant<Button>(control, b => b.DataContext is CalendarDayCellItem { IsSelected: true });
                Assert.NotNull(selectedBtn);
                selectedBtn!.Focus();
                FlushDispatcher(host.Dispatcher);

                var argsRight = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(selectedBtn)!, 0, Key.Right)
                {
                    RoutedEvent = Keyboard.PreviewKeyDownEvent
                };
                control.RaiseEvent(argsRight);
                Assert.Equal(new DateOnly(2026, 12, 14), arVm.SelectedDate);

                // UIA InvokePattern on Dec 20 cell
                var dec20Btn = FindDescendant<Button>(control, b => b.DataContext is CalendarDayCellItem c && c.Date == new DateOnly(2026, 12, 20));
                Assert.NotNull(dec20Btn);
                var peer = UIElementAutomationPeer.CreatePeerForElement(dec20Btn!);
                Assert.Contains("2026", peer.GetName(), StringComparison.Ordinal);
                var invoke = Assert.IsAssignableFrom<IInvokeProvider>(peer.GetPattern(PatternInterface.Invoke));
                invoke.Invoke();
                FlushDispatcher(host.Dispatcher);
                Assert.Equal(new DateOnly(2026, 12, 20), arVm.SelectedDate);

                // DataContext replacement and unload/reload
                var enVm = new CalendarViewModel(settings, culture: new CultureInfo("en-US"));
                enVm.SetDisplayDate(2026, 12, new DateOnly(2026, 12, 10));
                control.DataContext = enVm;
                host.UpdateLayout();
                Assert.Equal(FlowDirection.LeftToRight, ((Grid)control.Content).FlowDirection);
                Assert.Equal(new DateOnly(2026, 12, 10), enVm.SelectedDate);
            }
            finally
            {
                host.Close();
            }
        });
    }

    private static void RunOnSta(Action action) => RunSta(action);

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

    [Fact]
    public void CalendarControl_Enter_Space_And_UiaInvoke_SelectFocusedAndAdjacentMonthDates()
    {
        RunSta(() =>
        {
            var settingsSvc = new MoxiSettingsService(new InMemorySettingsStore());
            var calVm = new CalendarViewModel(settingsSvc, TimeProvider.System);
            calVm.SetDisplayDate(2026, 12, new DateOnly(2026, 12, 15));

            var calControl = new CalendarControl { DataContext = calVm, Width = 380, Height = 320 };
            var host = new Window
            {
                Width = 420,
                Height = 360,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Content = calControl,
            };

            try
            {
                host.Resources = CreateAppResources();
                host.Show();
                host.Activate();
                host.UpdateLayout();
                FlushDispatcher(host.Dispatcher);

                // 1. Focus Dec 22 and press Enter.
                var dec22Btn = FindDescendant<Button>(calControl, b => b.DataContext is CalendarDayCellItem c && c.Date == new DateOnly(2026, 12, 22));
                Assert.NotNull(dec22Btn);
                Keyboard.Focus(dec22Btn);
                FlushDispatcher(host.Dispatcher);
                var source = PresentationSource.FromVisual(dec22Btn)!;
                dec22Btn.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                dec22Btn.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Enter) { RoutedEvent = UIElement.KeyDownEvent });
                FlushDispatcher(host.Dispatcher);
                Assert.Equal(new DateOnly(2026, 12, 22), calVm.SelectedDate);

                // 2. Focus Dec 23 and press Space (KeyDown + KeyUp activates WPF Button).
                var dec23Btn = FindDescendant<Button>(calControl, b => b.DataContext is CalendarDayCellItem c && c.Date == new DateOnly(2026, 12, 23));
                Assert.NotNull(dec23Btn);
                Keyboard.Focus(dec23Btn);
                FlushDispatcher(host.Dispatcher);
                dec23Btn!.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                dec23Btn.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.KeyDownEvent });
                dec23Btn.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Space) { RoutedEvent = UIElement.KeyUpEvent });
                FlushDispatcher(host.Dispatcher);
                Assert.Equal(new DateOnly(2026, 12, 23), calVm.SelectedDate);

                // 3. UI Automation Invoke on adjacent-month cell (Jan 1, 2027) with bounded flush.
                var jan1Btn = FindDescendant<Button>(calControl, b => b.DataContext is CalendarDayCellItem c && c.Date == new DateOnly(2027, 1, 1));
                Assert.NotNull(jan1Btn);
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(jan1Btn!);
                var invoke = peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                    as System.Windows.Automation.Provider.IInvokeProvider;
                Assert.NotNull(invoke);
                invoke!.Invoke();
                FlushDispatcher(host.Dispatcher);
                Assert.Equal(new DateOnly(2027, 1, 1), calVm.SelectedDate);
                Assert.Equal(2027, calVm.DisplayYear);
                Assert.Equal(1, calVm.DisplayMonth);
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public void ClipboardControl_200PercentScaling_TabAndShiftTab_ScrollFooterActionsIntoView()
    {
        RunSta(() =>
        {
            var clipSvc = new FakeClipboardService();
            using var clipVm = new ClipboardViewModel(clipSvc, new ClipboardHistory());
            clipVm.EnableCommand.Execute(null);
            for (var i = 1; i <= 5; i++)
            {
                clipSvc.Emit($"Synthetic clipboard item {i} for 200% scaling verification");
            }

            clipVm.TogglePauseCommand.Execute(null);

            var clipControl = new ClipboardControl
            {
                DataContext = clipVm,
                Width = 360,
                Height = 250,
                LayoutTransform = new System.Windows.Media.ScaleTransform(2.0, 2.0),
            };
            var host = new Window
            {
                Width = 760,
                Height = 540,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Resources = CreateAppResources(),
                Content = clipControl,
            };

            try
            {
                host.Resources = CreateAppResources();
                host.Show();
                host.Activate();
                host.UpdateLayout();
                FlushDispatcher(host.Dispatcher);

                var outerScroll = FindDescendant<ScrollViewer>(clipControl, _ => true);
                Assert.NotNull(outerScroll);

                var searchBox = FindDescendant<TextBox>(clipControl, t => t.Name == "SearchBox");
                Assert.NotNull(searchBox);
                Assert.True(searchBox!.Focus());
                FlushDispatcher(host.Dispatcher);

                var visitedNames = new HashSet<string>(StringComparer.Ordinal);
                Button? disableBtn = null;
                for (var step = 0; step < 30; step++)
                {
                    if (Keyboard.FocusedElement is FrameworkElement fe)
                    {
                        fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
                        FlushDispatcher(host.Dispatcher);

                        if (Keyboard.FocusedElement is Button btn)
                        {
                            var aid = System.Windows.Automation.AutomationProperties.GetAutomationId(btn);
                            if (!string.IsNullOrEmpty(aid))
                            {
                                visitedNames.Add(aid);
                            }

                            if (aid == "ClipboardDisableButton")
                            {
                                disableBtn = btn;
                                // Verify outer ScrollViewer scrolled footer action into view.
                                var topLeft = btn.TranslatePoint(new Point(0, 0), outerScroll!);
                                Assert.InRange(topLeft.Y, -1.0, outerScroll!.ViewportHeight + 1.0);
                            }
                        }
                    }
                }

                Assert.Contains("ClipboardPauseButton", visitedNames);
                Assert.Contains("ClipboardClearButton", visitedNames);
                Assert.Contains("ClipboardDisableButton", visitedNames);
                Assert.NotNull(disableBtn);

                // Activate Disable and verify Cancel receives focus, Shift+Tab reaches Confirm, and Shift+Tab returns to SearchBox.
                var disablePeer = new System.Windows.Automation.Peers.ButtonAutomationPeer(disableBtn!);
                (disablePeer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke) as System.Windows.Automation.Provider.IInvokeProvider)!.Invoke();
                FlushDispatcher(host.Dispatcher);
                Assert.True(clipVm.IsConfirmingDisable);

                var confirmVisited = new HashSet<string>(StringComparer.Ordinal);
                if (Keyboard.FocusedElement is Button initialConfirmBtn)
                {
                    confirmVisited.Add(System.Windows.Automation.AutomationProperties.GetAutomationId(initialConfirmBtn));
                }

                for (var step = 0; step < 3; step++)
                {
                    if (Keyboard.FocusedElement is FrameworkElement fe)
                    {
                        fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                        FlushDispatcher(host.Dispatcher);
                        if (Keyboard.FocusedElement is Button btn)
                        {
                            confirmVisited.Add(System.Windows.Automation.AutomationProperties.GetAutomationId(btn));
                        }
                    }
                }

                Assert.Contains("ClipboardCancelDisableButton", confirmVisited);
                Assert.Contains("ClipboardConfirmDisableButton", confirmVisited);

                var returnedToSearch = false;
                for (var step = 0; step < 30; step++)
                {
                    if (Keyboard.FocusedElement is FrameworkElement fe)
                    {
                        fe.MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous));
                        FlushDispatcher(host.Dispatcher);
                        if (ReferenceEquals(Keyboard.FocusedElement, searchBox))
                        {
                            returnedToSearch = true;
                            break;
                        }
                    }
                }

                Assert.True(returnedToSearch);
            }
            finally
            {
                host.Close();
            }
        });
    }

    private static readonly object AppInitGate = new();
    private static System.Windows.Threading.Dispatcher? _sharedStaDispatcher;

    internal static void RunSta(Action action)
    {
        var dispatcher = EnsureSharedStaDispatcher();
        Exception? failure = null;
        dispatcher.Invoke(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });

        if (failure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static ResourceDictionary CreateAppResources()
    {
        var dict = new ResourceDictionary();
        foreach (var file in new[] { "Colors.xaml", "Typography.xaml", "Spacing.xaml", "Dimensions.xaml", "Animations.xaml", "Controls.xaml", "Settings.xaml" })
        {
            dict.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/Moxi;component/Themes/{file}", UriKind.Relative),
            });
        }

        dict["BooleanToVisibilityConverter"] = new BooleanToVisibilityConverter();
        return dict;
    }

    internal static System.Windows.Threading.Dispatcher EnsureSharedStaDispatcher()
    {
        lock (AppInitGate)
        {
            if (_sharedStaDispatcher is not null && !_sharedStaDispatcher.HasShutdownStarted)
            {
                return _sharedStaDispatcher;
            }

            using var ready = new ManualResetEventSlim(false);
            var thread = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    var app = new Moxi.App.App { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.InitializeComponent();
                }

                _sharedStaDispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                ready.Set();
                System.Windows.Threading.Dispatcher.Run();
            });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.Wait();
            return _sharedStaDispatcher!;
        }
    }

    private static void FlushDispatcher(System.Windows.Threading.Dispatcher dispatcher) =>
        dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T typed && predicate(typed))
            {
                return typed;
            }

            var nested = FindDescendant(child, predicate);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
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
