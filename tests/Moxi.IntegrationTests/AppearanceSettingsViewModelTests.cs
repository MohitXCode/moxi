using System.IO;
using Moxi.App.ViewModels.Settings;
using Moxi.Core.Configuration;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class AppearanceSettingsViewModelTests
{
    private sealed class FakeSettingsStore : ISettingsStore
    {
        private MoxiSettings _settings;
        public bool FailSaves { get; set; }

        public FakeSettingsStore(MoxiSettings? initial = null)
        {
            _settings = initial ?? new MoxiSettings();
        }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_settings);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (FailSaves)
            {
                throw new IOException("Simulated disk error");
            }

            _settings = settings;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ThemeAndPresetChange_PersistsToAuthoritativeService()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(20), action => action());
        vm.Theme = "Light";
        vm.AccentHexInput = "#66D9B3";
        vm.MotionMode = "Subtle";

        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal("Light", service.Current.Theme);
        Assert.Equal("#66D9B3", service.Current.Appearance.AccentColorHex);
        Assert.Equal("Subtle", service.Current.Appearance.MotionMode);
    }

    [Fact]
    public async Task InvalidHexInput_ShowsErrorAndNeverCorruptsPersistedValue()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(20), action => action());
        vm.AccentHexInput = "not-hex";
        vm.BackgroundHexInput = "#12";

        Assert.True(vm.HasAccentHexError);
        Assert.True(vm.HasBackgroundHexError);
        Assert.Equal(AppearanceSettings.DefaultAccentHex, vm.AccentColorHex);
        Assert.Equal(AppearanceSettings.DefaultBackgroundHex, vm.NotchBackgroundHex);

        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(AppearanceSettings.DefaultAccentHex, service.Current.Appearance.AccentColorHex);
        Assert.Equal(AppearanceSettings.DefaultBackgroundHex, service.Current.Appearance.NotchBackgroundHex);

        vm.AccentHexInput = "6BB8FF";
        Assert.False(vm.HasAccentHexError);
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal("#6BB8FF", service.Current.Appearance.AccentColorHex);
    }

    [Fact]
    public async Task FailedSliderSave_RetainsIntentAndSucceedsOnRetryWithoutReEdit()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        store.FailSaves = true;

        vm.CollapsedWidth = 220;
        vm.NotchBackgroundOpacity = 0.80;

        Assert.False(await vm.FlushPendingAsync());
        Assert.True(vm.HasSaveError);
        Assert.Equal(AppearanceSettings.DefaultCollapsedWidth, service.Current.Appearance.CollapsedWidth);

        store.FailSaves = false;
        // Retry without reassigning CollapsedWidth or NotchBackgroundOpacity.
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasSaveError);
        Assert.Equal(220, service.Current.Appearance.CollapsedWidth);
        Assert.Equal(0.80, service.Current.Appearance.NotchBackgroundOpacity, precision: 3);
    }

    [Fact]
    public async Task DiscardPendingChanges_RevertsToPersistedAndClearsErrors()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        store.FailSaves = true;
        vm.CollapsedHeight = 44;
        vm.AccentHexInput = "bad";
        Assert.False(await vm.FlushPendingAsync());

        vm.DiscardPendingChanges();

        Assert.Equal(AppearanceSettings.DefaultCollapsedHeight, vm.CollapsedHeight);
        Assert.Equal(AppearanceSettings.DefaultAccentHex, vm.AccentHexInput);
        Assert.False(vm.HasSaveError);
        Assert.False(vm.HasAccentHexError);
        Assert.False(vm.HasPendingChanges);
    }

    [Fact]
    public async Task ResetAppearance_ResetsOnlyThemeAndAppearance_PreservesUnrelatedSettings()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Theme = "Light",
            HoverToExpand = false,
            HoverDelayMs = 450,
            CollapseDelayMs = 900,
            RespectReducedMotion = false,
            CalendarFirstDayOfWeek = "Sunday",
            CalendarShowWeekNumbers = true,
            Appearance = new AppearanceSettings
            {
                AccentColorHex = "#F08080",
                NotchBackgroundHex = "#1A1A22",
                NotchBackgroundOpacity = 0.72,
                CollapsedWidth = 230,
                CollapsedHeight = 42,
                CollapsedCornerRadius = 20,
                ExpandedCornerRadius = 32,
                MotionMode = "Off",
            },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(20), action => action());
        await vm.ConfirmResetAppearanceAsync();

        Assert.Equal(MoxiSettings.DefaultTheme, service.Current.Theme);
        Assert.Equal(new AppearanceSettings(), service.Current.Appearance);

        // Unrelated settings must remain untouched.
        Assert.False(service.Current.HoverToExpand);
        Assert.Equal(450, service.Current.HoverDelayMs);
        Assert.Equal(900, service.Current.CollapseDelayMs);
        Assert.False(service.Current.RespectReducedMotion);
        Assert.Equal("Sunday", service.Current.CalendarFirstDayOfWeek);
        Assert.True(service.Current.CalendarShowWeekNumbers);
    }

    [Fact]
    public async Task ConcurrentGeneralAndAppearanceEdits_NeverOverwriteEachOther()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var settingsVm = new SettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        settingsVm.General.HoverDelayMs = 300;
        settingsVm.Appearance.Theme = "Dark";
        settingsVm.Appearance.CollapsedWidth = 212;
        settingsVm.General.CalendarShowWeekNumbers = true;

        Assert.True(await settingsVm.FlushPendingAsync());
        Assert.Equal(300, service.Current.HoverDelayMs);
        Assert.True(service.Current.CalendarShowWeekNumbers);
        Assert.Equal("Dark", service.Current.Theme);
        Assert.Equal(212, service.Current.Appearance.CollapsedWidth);
    }

    [Fact]
    public void SettingsSearchCatalog_FindsAppearanceEntries()
    {
        Assert.Contains(SettingsSearchCatalog.Search("theme"), x => x.Section == SettingsSectionId.Appearance);
        Assert.Contains(SettingsSearchCatalog.Search("accent"), x => x.Section == SettingsSectionId.Appearance);
        Assert.Contains(SettingsSearchCatalog.Search("opacity"), x => x.Section == SettingsSectionId.Appearance);
        Assert.Contains(SettingsSearchCatalog.Search("radius"), x => x.Section == SettingsSectionId.Appearance);
        Assert.Contains(SettingsSearchCatalog.Search("reset"), x => x.Section == SettingsSectionId.Appearance);
    }

    [Fact]
    public async Task FailedReset_RetainsPendingSlidersAndResetIntent_AndRetryCommitsDefaults()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Theme = "Light",
            HoverDelayMs = 420,
            Appearance = new AppearanceSettings { CollapsedWidth = 240, AccentColorHex = "#66D9B3" },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        store.FailSaves = true;

        vm.CollapsedWidth = 252;
        vm.Theme = "Dark";
        Assert.False(await vm.ConfirmResetAppearanceAsync());
        Assert.True(vm.HasSaveError);
        Assert.True(vm.HasPendingChanges);
        Assert.Equal(240, service.Current.Appearance.CollapsedWidth);
        Assert.Equal("Light", service.Current.Theme);

        // Restore storage and retry via FlushPendingAsync (exit/retry path) without re-clicking Reset.
        store.FailSaves = false;
        Assert.True(await vm.FlushPendingAsync());
        Assert.False(vm.HasSaveError);
        Assert.Equal(MoxiSettings.DefaultTheme, service.Current.Theme);
        Assert.Equal(new AppearanceSettings(), service.Current.Appearance);
        Assert.Equal(420, service.Current.HoverDelayMs);
    }

    [Fact]
    public async Task InvalidHexDraft_FollowedBySuccessfulReset_ClearsErrorsAndRestoresDefaultHex()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Appearance = new AppearanceSettings { AccentColorHex = "#F08080", NotchBackgroundHex = "#FFFFFF" },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        vm.AccentHexInput = "not-a-hex";
        Assert.True(vm.HasAccentHexError);

        Assert.True(await vm.ConfirmResetAppearanceAsync());
        Assert.False(vm.HasAccentHexError);
        Assert.Equal(AppearanceSettings.DefaultAccentHex, vm.AccentHexInput);
        Assert.Equal(AppearanceSettings.DefaultBackgroundHex, vm.BackgroundHexInput);
    }

    [Fact]
    public void PreviewGeometry_ClampsCornerRadiusForMinHeightAndMaxRadius()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        vm.CollapsedWidth = AppearanceSettings.MinCollapsedWidth;
        vm.CollapsedHeight = AppearanceSettings.MinCollapsedHeight;
        vm.CollapsedCornerRadius = AppearanceSettings.MaxCollapsedCornerRadius;

        Assert.True(vm.EffectiveCollapsedCornerRadius <= vm.CollapsedHeight - 4.0);
        Assert.True(vm.EffectiveCollapsedCornerRadius <= vm.CollapsedWidth / 2.0);
    }

    [Fact]
    public void PreviewPalette_MatchesDerivedContrastOnWhiteAndBlackNotchBackgrounds()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        vm.BackgroundHexInput = "#FFFFFF";
        var lightInk = ((System.Windows.Media.SolidColorBrush)vm.PreviewPrimaryTextBrush).Color;
        Assert.True(ColorContrast.GetContrastRatio((lightInk.R, lightInk.G, lightInk.B), (0xFF, 0xFF, 0xFF)) >= ColorContrast.NormalTextAaRatio);

        vm.BackgroundHexInput = "#050505";
        var darkInk = ((System.Windows.Media.SolidColorBrush)vm.PreviewPrimaryTextBrush).Color;
        Assert.True(ColorContrast.GetContrastRatio((darkInk.R, darkInk.G, darkInk.B), (0x05, 0x05, 0x05)) >= ColorContrast.NormalTextAaRatio);
    }

    [Fact]
    public async Task CancelledReset_LeavesPendingEditsUntouched()
    {
        var store = new FakeSettingsStore();
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        vm.CollapsedWidth = 224;
        vm.RequestResetAppearanceCommand.Execute(null);
        Assert.True(vm.IsResetConfirmationVisible);

        vm.CancelResetAppearanceCommand.Execute(null);
        Assert.False(vm.IsResetConfirmationVisible);
        Assert.True(await vm.FlushPendingAsync());
        Assert.Equal(224, service.Current.Appearance.CollapsedWidth);
    }

    [Fact]
    public async Task FailedReset_ThenNewerDiscreteEditsCommit_RetryResetPreservesNewerValues()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Theme = "Dark",
            HoverDelayMs = 310,
            Appearance = new AppearanceSettings
            {
                AccentColorHex = "#F08080",
                NotchBackgroundHex = "#1A1A22",
                CollapsedWidth = 240,
                MotionMode = "Off",
            },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());

        // 1. Reset fails and remains pending.
        store.FailSaves = true;
        Assert.False(await vm.ConfirmResetAppearanceAsync());
        Assert.True(vm.HasSaveError);
        Assert.True(vm.HasPendingChanges);

        // 2. Storage recovers; user makes newer discrete edits that commit immediately.
        store.FailSaves = false;
        vm.AccentHexInput = "#66D9B3";
        vm.Theme = "Light";
        vm.BackgroundHexInput = "#FFFFFF";
        vm.MotionMode = "Subtle";
        vm.CollapsedWidth = 212;

        // 3. Retry pending reset during close/shutdown.
        Assert.True(await vm.FlushPendingAsync());

        // Newer edits made after the failed reset MUST survive; older pre-reset values must NOT remain.
        Assert.Equal("#66D9B3", service.Current.Appearance.AccentColorHex);
        Assert.Equal("Light", service.Current.Theme);
        Assert.Equal("#FFFFFF", service.Current.Appearance.NotchBackgroundHex);
        Assert.Equal("Subtle", service.Current.Appearance.MotionMode);
        Assert.Equal(212, service.Current.Appearance.CollapsedWidth);
        Assert.Equal(310, service.Current.HoverDelayMs);
    }

    [Fact]
    public async Task FailedReset_ThenSecondReset_CommitsDefaults()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Theme = "Light",
            Appearance = new AppearanceSettings { AccentColorHex = "#F08080", CollapsedWidth = 250 },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        store.FailSaves = true;
        Assert.False(await vm.ConfirmResetAppearanceAsync());

        store.FailSaves = false;
        vm.AccentHexInput = "#66D9B3";
        Assert.True(await vm.ConfirmResetAppearanceAsync());

        Assert.Equal(MoxiSettings.DefaultTheme, service.Current.Theme);
        Assert.Equal(new AppearanceSettings(), service.Current.Appearance);
    }

    [Fact]
    public async Task FailedReset_ThenExplicitDiscard_RevertsWithoutResettingPersistedSettings()
    {
        var store = new FakeSettingsStore(new MoxiSettings
        {
            Theme = "Light",
            Appearance = new AppearanceSettings { AccentColorHex = "#F08080", CollapsedWidth = 230 },
        });
        var service = new MoxiSettingsService(store);
        await service.LoadAsync();

        using var vm = new AppearanceSettingsViewModel(service, TimeSpan.FromMilliseconds(500), action => action());
        store.FailSaves = true;
        Assert.False(await vm.ConfirmResetAppearanceAsync());

        vm.DiscardPendingChanges();

        Assert.False(vm.HasSaveError);
        Assert.False(vm.HasPendingChanges);
        Assert.Equal("Light", service.Current.Theme);
        Assert.Equal("#F08080", service.Current.Appearance.AccentColorHex);
        Assert.Equal(230, service.Current.Appearance.CollapsedWidth);
    }
}
