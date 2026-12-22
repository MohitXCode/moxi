using Moxi.Core.Behavior;
using Moxi.Core.Configuration;
using Moxi.Core.Platform;
using Xunit;

namespace Moxi.UnitTests;

public sealed class BehaviorAndDisplayTests
{
    private static readonly DisplayInfo Primary1080 = new(@"\\.\DISPLAY1", IsPrimary: true, 1920, 1080, 1.0, 1.0, 0, 0);
    private static readonly DisplayInfo SecondaryNeg = new(@"\\.\DISPLAY2", IsPrimary: false, 2560, 1440, 1.25, 1.25, -2560, 0);

    [Fact]
    public void VisibilityPolicy_HiddenStartup_WithoutTray_FallsBackToVisible()
    {
        var policy = new VisibilityPolicy();
        policy.InitializeStartup(startHiddenInTray: true, trayAvailable: false);

        Assert.True(policy.ShouldBeVisible);
        Assert.False(policy.UserHidden);
    }

    [Fact]
    public void VisibilityPolicy_FullscreenExit_DoesNotRestoreManuallyHiddenNotch()
    {
        var policy = new VisibilityPolicy();
        policy.InitializeStartup(startHiddenInTray: false, trayAvailable: true);
        policy.SetFullscreenSuppressed(true);
        Assert.False(policy.ShouldBeVisible);

        policy.SetUserHidden(true);
        policy.SetFullscreenSuppressed(false);
        Assert.False(policy.ShouldBeVisible);
    }

    [Fact]
    public void VisibilityPolicy_ExplicitShow_OverridesFullscreenSuppression()
    {
        var policy = new VisibilityPolicy();
        policy.SetFullscreenSuppressed(true);
        Assert.False(policy.ShouldBeVisible);

        policy.RequestExplicitShow();
        Assert.True(policy.ShouldBeVisible);
    }

    [Fact]
    public void VisibilityPolicy_DisplaySleep_HidesAndRestoresPriorState()
    {
        var policy = new VisibilityPolicy();
        policy.SetDisplayAsleep(true);
        Assert.False(policy.ShouldBeVisible);

        policy.SetDisplayAsleep(false);
        Assert.True(policy.ShouldBeVisible);
    }

    [Fact]
    public void DisplaySelectionPolicy_PrimaryActiveSpecificAndFallback()
    {
        var displays = new[] { Primary1080, SecondaryNeg };

        Assert.Equal(Primary1080, DisplaySelectionPolicy.ResolveDisplay(displays, DisplaySelectionPolicy.ModePrimary, @"\\.\DISPLAY2"));
        Assert.Equal(SecondaryNeg, DisplaySelectionPolicy.ResolveDisplay(displays, DisplaySelectionPolicy.ModeActive, null, @"\\.\DISPLAY2"));
        Assert.Equal(SecondaryNeg, DisplaySelectionPolicy.ResolveDisplay(displays, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2"));
        Assert.Equal(Primary1080, DisplaySelectionPolicy.ResolveDisplay(displays, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY9"));
        Assert.False(DisplaySelectionPolicy.IsPreferredDisplayAvailable(displays, @"\\.\DISPLAY9"));
    }

    [Fact]
    public void DisplaySelectionPolicy_ClampsPositionAndHandlesNegativeMixedDpi()
    {
        var center = DisplaySelectionPolicy.CalculatePlacement(Primary1080, 440, 340, HorizontalNotchPosition.Center, 0);
        Assert.Equal((1920 - 440) / 2.0, center.Left);
        Assert.Equal(0, center.Top);

        var leftClamped = DisplaySelectionPolicy.CalculatePlacement(Primary1080, 440, 340, HorizontalNotchPosition.Left, -400);
        Assert.Equal(0, leftClamped.Left);

        var rightClamped = DisplaySelectionPolicy.CalculatePlacement(Primary1080, 440, 340, HorizontalNotchPosition.Right, 400);
        Assert.Equal(1920 - 440, rightClamped.Left);

        // Negative bounds with 1.25x DPI scale: DipLeft = -2048, DipWidth = 2048.
        var negRight = DisplaySelectionPolicy.CalculatePlacement(SecondaryNeg, 440, 340, HorizontalNotchPosition.Right, 400);
        Assert.Equal(SecondaryNeg.DipLeft + SecondaryNeg.DipWidth - 440, negRight.Left);
    }

    [Fact]
    public void BehaviorValidator_ClampsOffsetAndNormalizesInvalidEnum()
    {
        var normalized = BehaviorValidator.Normalize(new BehaviorSettings
        {
            HorizontalPosition = (HorizontalNotchPosition)999,
            HorizontalOffsetDip = 900,
        });

        Assert.Equal(HorizontalNotchPosition.Center, normalized.HorizontalPosition);
        Assert.Equal(BehaviorSettings.MaxHorizontalOffsetDip, normalized.HorizontalOffsetDip);
    }

    [Fact]
    public async Task SettingsService_EnsureLoadedAsync_LoadsFromStoreOnce()
    {
        var store = new CountingSettingsStore();
        using var service = new MoxiSettingsService(store);

        _ = await service.EnsureLoadedAsync();
        _ = await service.EnsureLoadedAsync();

        Assert.Equal(1, store.LoadCount);
    }

    private sealed class CountingSettingsStore : ISettingsStore
    {
        public int LoadCount { get; private set; }
        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            LoadCount++;
            return Task.FromResult(new MoxiSettings());
        }

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public void SchemaV3Migration_PreservesLegacyLaunchAtStartupWithoutAutoConfirming()
    {
        const string legacyV3 = """
            {
              "schemaVersion": 3,
              "theme": "Dark",
              "launchAtStartup": true,
              "hoverDelayMs": 180
            }
            """;

        var migrated = SettingsMigration.DeserializeAndMigrate(legacyV3);
        Assert.Equal(MoxiSettings.CurrentSchemaVersion, migrated.SchemaVersion);
        Assert.Equal("Dark", migrated.Theme);
        Assert.Equal(180, migrated.HoverDelayMs);
        Assert.True(migrated.LaunchAtStartup);
        Assert.False(migrated.Behavior.StartupOptInConfirmed);
        Assert.False(migrated.Behavior.StartHiddenInTray);
        Assert.False(migrated.Behavior.HideInFullscreen);
        Assert.Equal(Moxi.Core.Shortcuts.ShortcutGesture.DefaultToggleExpand, migrated.Shortcuts.GetBinding(Moxi.Core.Shortcuts.ShortcutAction.ToggleExpand).Gesture);
    }
}
