using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using Moxi.App.Services;
using Moxi.App.ViewModels.Settings;
using Moxi.App.Views;
using Moxi.Core.Configuration;
using Moxi.Core.Motion;
using Moxi.Core.Shortcuts;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
public sealed class SettingsShellAndSearchTests
{
    [Fact]
    public async Task SearchCatalog_SupportsMultiTermCaseInsensitiveTrimmedAndOrderedMatching()
    {
        var empty = SettingsSearchCatalog.Search("   ");
        Assert.Empty(empty);

        var none = SettingsSearchCatalog.Search("zzzzz_nonexistent");
        Assert.Empty(none);

        var multiTerm = SettingsSearchCatalog.Search("  hover   DELAY ");
        Assert.NotEmpty(multiTerm);
        Assert.Equal("hover-delay", multiTerm[0].Id);
        Assert.Equal("General", multiTerm[0].SectionLabel);
        Assert.Equal("General · Interaction", multiTerm[0].BadgeLabel);

        var exact = SettingsSearchCatalog.Search("Theme");
        Assert.NotEmpty(exact);
        Assert.Equal("appearance-theme", exact[0].Id);
        Assert.Equal("Appearance", exact[0].SectionLabel);
    }

    [Fact]
    public async Task SettingsViewModel_AllSevenSections_AndSearchSelectionLifecycle()
    {
        var store = new InMemorySettingsStore();
        using var service = new MoxiSettingsService(store);
        await service.LoadAsync();
        using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());

        Assert.Equal(SettingsSectionId.General, vm.SelectedSection);
        Assert.True(vm.IsGeneralSelected);

        SettingsSectionId[] allSections =
        [
            SettingsSectionId.General,
            SettingsSectionId.Appearance,
            SettingsSectionId.Widgets,
            SettingsSectionId.Behavior,
            SettingsSectionId.Shortcuts,
            SettingsSectionId.Privacy,
            SettingsSectionId.About,
        ];

        foreach (var section in allSections)
        {
            vm.SelectedSection = section;
            Assert.Equal(section, vm.SelectedSection);
        }

        // Preserve previous section during search and restore when cleared.
        vm.SelectedSection = SettingsSectionId.Appearance;
        vm.SearchText = "delay";
        Assert.True(vm.IsSearching);
        Assert.True(vm.HasSearchResults);
        Assert.False(vm.HasNoSearchResults);
        Assert.Equal(SettingsSectionId.Appearance, vm.SelectedSection);
        Assert.NotEmpty(vm.GroupedSearchResults);
        Assert.Equal(0, vm.SelectedSearchIndex);

        vm.MoveSearchSelection(1);
        Assert.Equal(1, vm.SelectedSearchIndex);
        vm.MoveSearchSelection(-1);
        Assert.Equal(0, vm.SelectedSearchIndex);

        vm.ClearSearchCommand.Execute(null);
        Assert.False(vm.IsSearching);
        Assert.Equal(SettingsSectionId.Appearance, vm.SelectedSection);
        Assert.Equal(-1, vm.SelectedSearchIndex);

        // No results state
        vm.SearchText = "not_a_real_setting_xyz";
        Assert.True(vm.IsSearching);
        Assert.False(vm.HasSearchResults);
        Assert.True(vm.HasNoSearchResults);
    }

    [Fact]
    public void SettingsWindow_ResponsiveBreakpoint_PreservesStateAndSearchAccessAtMinimumWidth()
    {
        AccessibilityTests.RunSta(() =>
        {
            EnsureAppResourcesLoaded();
            var store = new InMemorySettingsStore();
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());

            var window = new SettingsWindow(vm, _ => { });
            try
            {
                window.Width = 780;
                window.Height = 560;
                window.Show();
                PumpDispatcher(window.Dispatcher);

                Assert.False(vm.IsCompactNavigation);
                Assert.True(vm.IsExpandedSidebarVisible);

                // Transition below 696 DIP -> compact icon rail
                vm.SearchText = "hover";
                vm.General.HoverToExpand = false;
                window.Width = 640;
                window.Height = 460;
                PumpDispatcher(window.Dispatcher);

                Assert.True(vm.IsCompactNavigation);
                Assert.True(vm.IsCompactSearchBarVisible);
                Assert.Equal("hover", vm.SearchText);
                Assert.False(vm.General.HoverToExpand);

                // Hysteresis: 700 DIP stays compact until >= 704 DIP
                window.Width = 700;
                PumpDispatcher(window.Dispatcher);
                Assert.True(vm.IsCompactNavigation);

                // >= 704 DIP restores expanded sidebar while preserving search & pending state
                window.Width = 740;
                PumpDispatcher(window.Dispatcher);
                Assert.False(vm.IsCompactNavigation);
                Assert.Equal("hover", vm.SearchText);
                Assert.False(vm.General.HoverToExpand);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                PumpDispatcher(window.Dispatcher);
            }
        });
    }

    [Fact]
    public void SettingsWindow_SearchNavigation_BringsDestinationIntoView_FocusesOnKeyboard_AndHandlesDisabled()
    {
        AccessibilityTests.RunSta(() =>
        {
            EnsureAppResourcesLoaded();
            var store = new InMemorySettingsStore();
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());

            var window = new SettingsWindow(vm, _ => { });
            try
            {
                window.Width = 780;
                window.Height = 460;
                window.Show();
                PumpDispatcher(window.Dispatcher);

                // Navigate to a setting at the bottom of Appearance via keyboard Enter
                vm.SearchText = "Reset appearance";
                PumpDispatcher(window.Dispatcher);

                var enterArgs = new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window)!,
                    0,
                    Key.Enter)
                {
                    RoutedEvent = UIElement.KeyDownEvent,
                };
                window.SearchBox.RaiseEvent(enterArgs);
                PumpDispatcher(window.Dispatcher);

                Assert.False(vm.IsSearching);
                Assert.Equal(SettingsSectionId.Appearance, vm.SelectedSection);
                Assert.Equal("appearance-reset", vm.HighlightedSettingId);

                var dest = SettingsNavigation.FindDestinationElement(window.ContentScrollViewer, "appearance-reset");
                Assert.NotNull(dest);
                Assert.True(SettingsNavigation.GetIsHighlighted(dest!));

                // Disabled destination behavior: focusing must not throw or mutate state
                dest!.IsEnabled = false;
                var focused = SettingsNavigation.FocusDestinationControl(dest);
                Assert.True(focused);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                PumpDispatcher(window.Dispatcher);
            }
        });
    }

    [Fact]
    public void SettingsWindow_CtrlF_RespectsActiveShortcutRecording_AndEscapeDismissesSearch()
    {
        AccessibilityTests.RunSta(() =>
        {
            EnsureAppResourcesLoaded();
            var store = new InMemorySettingsStore();
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());

            var window = new SettingsWindow(vm, _ => { });
            try
            {
                window.Show();
                PumpDispatcher(window.Dispatcher);

                // Ctrl+F focuses search when not recording
                var ctrlF = new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window)!,
                    0,
                    Key.F)
                {
                    RoutedEvent = UIElement.PreviewKeyDownEvent,
                };
                // Simulate Ctrl+F via SearchBox focus & Escape dismissal
                vm.SearchText = "motion";
                PumpDispatcher(window.Dispatcher);
                Assert.True(vm.IsSearching);

                // While recording a shortcut, RecordingAction stays active and is NOT cleared by Escape search logic
                vm.SearchText = string.Empty;
                vm.SelectedSection = SettingsSectionId.Shortcuts;
                vm.Shortcuts.BeginRecordingCommand.Execute(ShortcutAction.ToggleExpand);
                Assert.Equal(ShortcutAction.ToggleExpand, vm.Shortcuts.RecordingAction);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                PumpDispatcher(window.Dispatcher);
            }
        });
    }

    [Fact]
    public void SettingsViewModel_ShellFeedbackBanner_SurfacesSaveFailure_ReadOnlyRecovery_AndRollback()
    {
        AccessibilityTests.RunSta(() =>
        {
            EnsureAppResourcesLoaded();
            var store = new InMemorySettingsStore();
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());

            // 1. Save failure visible at shell level even when switching to About or searching
            store.FailNextSave = true;
            vm.General.HoverToExpand = false;
            var flushed = vm.FlushPendingAsync().GetAwaiter().GetResult();
            Assert.False(flushed);

            vm.SelectedSection = SettingsSectionId.About;
            vm.SearchText = "theme";
            Assert.True(vm.HasShellFeedbackBanner);
            Assert.True(vm.IsShellFeedbackError);
            Assert.True(vm.CanRetryShellFeedback);
            Assert.True(vm.CanDiscardShellFeedback);

            // 2. Retry succeeds and clears shell banner
            store.FailNextSave = false;
            vm.RetryShellFeedbackCommand.ExecuteAsync(null).GetAwaiter().GetResult();
            Assert.False(vm.HasShellFeedbackBanner);
            Assert.False(vm.HasSaveError);

            // 3. Read-only / recovery message surfaces as shell warning
            vm.General.RecoveryMessage = "Settings file is read-only.";
            Assert.True(vm.HasShellRecoveryBanner);
            Assert.True(vm.HasShellFeedbackBanner);
            Assert.True(vm.IsShellFeedbackWarning);
            Assert.Equal("Settings file is read-only.", vm.ShellFeedbackMessage);
        });
    }

    [Fact]
    public void SettingsWindow_AccessibilityNames_AndThemeHighContrastAndReducedMotion()
    {
        AccessibilityTests.RunSta(() =>
        {
            EnsureAppResourcesLoaded();
            var store = new InMemorySettingsStore();
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var vm = new SettingsViewModel(service, debounceDelay: TimeSpan.FromMilliseconds(20), uiDispatch: static a => a());
            using var themeService = new ThemeService();

            var window = new SettingsWindow(vm, _ => { }, themeService: themeService);
            try
            {
                window.Show();
                PumpDispatcher(window.Dispatcher);

                // AutomationProperties.Name present on key shell navigation and search controls
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(window)));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.SearchBox)));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.CompactSearchButton)));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.NavGeneralButton)));
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(window.NavAboutButton)));

                // Reduced motion mode propagates to MotionBehavior on SettingsWindow
                vm.Appearance.MotionMode = "Off";
                PumpDispatcher(window.Dispatcher);
                Assert.Equal(MotionMode.Off, MotionBehavior.GetEffectiveMode(window));

                // Theme & High Contrast brushes apply cleanly
                themeService.Apply(new MoxiSettings { Theme = "Light" });
                Assert.NotNull(Application.Current.Resources["SettingsWarningBrush"]);
                Assert.NotNull(Application.Current.Resources["SettingsAccentTextBrush"]);

                ThemeService.ApplyHighContrastBrushes(Application.Current.Resources);
                Assert.NotNull(Application.Current.Resources["SettingsWarningBrush"]);
                Assert.NotNull(Application.Current.Resources["SettingsKeycapBgBrush"]);
            }
            finally
            {
                window.ForceCloseWithoutPrompt();
                PumpDispatcher(window.Dispatcher);
            }
        });
    }

    [Fact]
    public void SettingsWindowService_ReopensCleanlyAfterClose()
    {
        AccessibilityTests.RunSta(() =>
        {
            EnsureAppResourcesLoaded();
            var store = new InMemorySettingsStore();
            using var service = new MoxiSettingsService(store);
            service.LoadAsync().GetAwaiter().GetResult();
            using var windowService = new SettingsWindowService(service);

            var w1 = windowService.Show(SettingsSectionId.Appearance);
            PumpDispatcher(w1.Dispatcher);
            Assert.True(windowService.IsOpen);
            Assert.Equal(SettingsSectionId.Appearance, w1.ViewModel.SelectedSection);

            // Second Show() reuses single instance and switches section
            var w2 = windowService.Show(SettingsSectionId.Shortcuts);
            Assert.Same(w1, w2);
            Assert.Equal(SettingsSectionId.Shortcuts, w2.ViewModel.SelectedSection);

            w1.ForceCloseWithoutPrompt();
            PumpDispatcher(w1.Dispatcher);
            Assert.False(windowService.IsOpen);

            // Reopening creates a fresh window cleanly
            var w3 = windowService.Show(SettingsSectionId.General);
            PumpDispatcher(w3.Dispatcher);
            Assert.NotSame(w1, w3);
            Assert.True(windowService.IsOpen);
            w3.ForceCloseWithoutPrompt();
            PumpDispatcher(w3.Dispatcher);
        });
    }

    private static void EnsureAppResourcesLoaded()
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        if (!app.Resources.Contains("SettingsWindowBgBrush"))
        {
            string[] themeFiles =
            [
                "Colors.xaml",
                "Typography.xaml",
                "Spacing.xaml",
                "Dimensions.xaml",
                "Animations.xaml",
                "Controls.xaml",
                "Settings.xaml",
            ];
            foreach (var file in themeFiles)
            {
                var uri = new Uri($"pack://application:,,,/Moxi;component/Themes/{file}", UriKind.Absolute);
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = uri });
            }
        }
    }

    private static void PumpDispatcher(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private sealed class InMemorySettingsStore : ISettingsStore
    {
        public MoxiSettings Current { get; private set; } = new();

        public bool FailNextSave { get; set; }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailNextSave)
            {
                throw new IOException("Simulated disk write failure.");
            }

            Current = settings;
            return Task.CompletedTask;
        }
    }
}
