using Moxi.Core.Behavior;
using Moxi.Core.Platform;
using Xunit;

namespace Moxi.UnitTests;

public sealed class DisplayCompatibilityTests
{
    public static IEnumerable<object?[]> SeventeenMonitorConfigurations()
    {
        // 1. Single 1920x1080 @ 100%
        yield return ["Single_1080p_100", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 2. Single 2560x1440 @ 125%
        yield return ["Single_1440p_125", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 2560, 1440, 1.25, 1.25) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 3. Single 3840x2160 @ 150%
        yield return ["Single_4K_150", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 3840, 2160, 1.5, 1.5) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 4. 4K @ 200%
        yield return ["Single_4K_200", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 3840, 2160, 2.0, 2.0) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 5. Secondary left of primary (negative X)
        yield return ["Secondary_Left_NegativeX", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 1920, 1080, 1.0, 1.0, -1920, 0) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 6. Secondary above primary (negative Y)
        yield return ["Secondary_Above_NegativeY", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 1920, 1080, 1.0, 1.0, 0, -1080) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 7. Different vertical alignments
        yield return ["Different_Vertical_Alignment", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 2560, 1440, 1.0, 1.0, 1920, -200) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 8. Mixed 100% and 150% DPI
        yield return ["Mixed_100_150_DPI", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 1.5, 1.5, 1920, 0) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 9. Mixed 125% and 200% DPI
        yield return ["Mixed_125_200_DPI", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 2560, 1440, 1.25, 1.25, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 2.0, 2.0, -3840, 0) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 10. Portrait secondary monitor
        yield return ["Portrait_Secondary", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 1080, 1920, 1.0, 1.0, 1920, -400) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 11. Ultrawide primary display
        yield return ["Ultrawide_3440x1440", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 3440, 1440, 1.0, 1.0) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 12. Small working area
        yield return ["Small_WorkArea_1024x768", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1024, 768, 1.0, 1.0, 0, 0, 0, 40, 1024, 728) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 13. Preferred monitor disconnected -> fallback to primary
        yield return ["Preferred_Disconnected", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY1"];
        // 14. Preferred monitor reconnected
        yield return ["Preferred_Reconnected", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0), new DisplayInfo(@"\\.\DISPLAY2", false, 2560, 1440, 1.25, 1.25, 1920, 0) }, DisplaySelectionPolicy.ModeSpecific, @"\\.\DISPLAY2", null, @"\\.\DISPLAY2"];
        // 15. Primary monitor changed
        yield return ["Primary_Changed", new[] { new DisplayInfo(@"\\.\DISPLAY1", false, 1920, 1080, 1.0, 1.0, -1920, 0), new DisplayInfo(@"\\.\DISPLAY2", true, 2560, 1440, 1.25, 1.25, 0, 0) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY2"];
        // 16. Resolution changed during expansion
        yield return ["Resolution_Changed_1280x720", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1280, 720, 1.0, 1.0) }, DisplaySelectionPolicy.ModePrimary, null, null, @"\\.\DISPLAY1"];
        // 17. Active cursor monitor at 200% DPI
        yield return ["Active_Cursor_200_DPI", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0), new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 2.0, 2.0, 1920, 0) }, DisplaySelectionPolicy.ModeActive, null, @"\\.\DISPLAY2", @"\\.\DISPLAY2"];
    }

    [Theory]
    [MemberData(nameof(SeventeenMonitorConfigurations))]
    public void PhysicalAndDipPlacement_RemainsWithinResolvedMonitorBounds(
        string scenario,
        DisplayInfo[] displays,
        string mode,
        string? preferred,
        string? active,
        string expectedDevice)
    {
        Assert.False(string.IsNullOrEmpty(scenario));
        var resolved = DisplaySelectionPolicy.ResolveDisplay(displays, mode, preferred, active);
        Assert.NotNull(resolved);
        Assert.Equal(expectedDevice, resolved!.DeviceName);

        foreach (var pos in Enum.GetValues<HorizontalNotchPosition>())
        {
            foreach (var offset in new[] { -400, 0, 400 })
            {
                var (x, y, w, h) = DisplaySelectionPolicy.CalculatePhysicalPlacement(resolved, 440, 320, pos, offset);
                Assert.True(x >= resolved.BoundsLeft, $"{scenario}/{pos}/{offset}: x={x} < BoundsLeft={resolved.BoundsLeft}");
                Assert.True(x + w <= resolved.BoundsLeft + resolved.Width, $"{scenario}/{pos}/{offset}: right={x + w} > monitor right");
                Assert.Equal((int)Math.Round(resolved.BoundsTop), y);
                Assert.Equal((int)Math.Round(440 * resolved.EffectiveDpiScaleX), w);
                Assert.Equal((int)Math.Round(320 * resolved.EffectiveDpiScaleY), h);
            }
        }
    }

    public static IEnumerable<object?[]> SettingsPlacementScenarios()
    {
        var primary100 = new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0, 0, 0, 1920, 1032);

        // 1. Secondary display at 150% DPI
        yield return ["Secondary_150_DPI", new[] { primary100, new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 1.5, 1.5, 1920, 0, 1920, 0, 3840, 2088) }, 2100, 100, 1170, 840, @"\\.\DISPLAY2", @"\\.\DISPLAY2"];
        // 2. Secondary display at 200% DPI
        yield return ["Secondary_200_DPI", new[] { primary100, new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 2.0, 2.0, 1920, 0, 1920, 0, 3840, 2064) }, 2200, 120, 1560, 1120, @"\\.\DISPLAY2", @"\\.\DISPLAY2"];
        // 3. Secondary monitor left of primary (negative X)
        yield return ["Secondary_Left_NegativeX", new[] { primary100, new DisplayInfo(@"\\.\DISPLAY2", false, 1920, 1080, 1.0, 1.0, -1920, 0, -1920, 0, 1920, 1032) }, -1600, 100, 780, 560, @"\\.\DISPLAY2", @"\\.\DISPLAY2"];
        // 4. Secondary monitor above primary (negative Y)
        yield return ["Secondary_Above_NegativeY", new[] { primary100, new DisplayInfo(@"\\.\DISPLAY2", false, 1920, 1080, 1.0, 1.0, 0, -1080, 0, -1080, 1920, 1032) }, 200, -900, 780, 560, @"\\.\DISPLAY2", @"\\.\DISPLAY2"];
        // 5. Portrait secondary monitor
        yield return ["Secondary_Portrait", new[] { primary100, new DisplayInfo(@"\\.\DISPLAY2", false, 1080, 1920, 1.0, 1.0, 1920, -200, 1920, -200, 1080, 1872) }, 2000, 50, 780, 560, @"\\.\DISPLAY2", @"\\.\DISPLAY2"];
        // 6. Monitor removal during Settings interaction (preferred \\.\DISPLAY2 gone -> clamp to primary)
        yield return ["Monitor_Removed_Fallback", new[] { primary100 }, 2400, 150, 780, 560, @"\\.\DISPLAY2", @"\\.\DISPLAY1"];
        // 7. Taskbar at top
        yield return ["Taskbar_Top", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0, 0, 48, 1920, 1032) }, 100, 0, 780, 560, @"\\.\DISPLAY1", @"\\.\DISPLAY1"];
        // 8. Taskbar at left
        yield return ["Taskbar_Left", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0, 64, 0, 1856, 1080) }, 0, 100, 780, 560, @"\\.\DISPLAY1", @"\\.\DISPLAY1"];
        // 9. Taskbar at right
        yield return ["Taskbar_Right", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0, 0, 0, 1856, 1080) }, 1400, 100, 780, 560, @"\\.\DISPLAY1", @"\\.\DISPLAY1"];
        // 10. Very small working area (< MinWidth/MinHeight)
        yield return ["Very_Small_WorkArea", new[] { new DisplayInfo(@"\\.\DISPLAY1", true, 520, 380, 1.0, 1.0, 0, 0, 0, 0, 520, 360) }, 50, 50, 780, 560, @"\\.\DISPLAY1", @"\\.\DISPLAY1"];
        // 11. Window spanning two displays (majority on DISPLAY2)
        yield return ["Spanning_Two_Displays", new[] { primary100, new DisplayInfo(@"\\.\DISPLAY2", false, 1920, 1080, 1.0, 1.0, 1920, 0, 1920, 0, 1920, 1032) }, 1800, 100, 780, 560, null, @"\\.\DISPLAY2"];
    }

    [Theory]
    [MemberData(nameof(SettingsPlacementScenarios))]
    public void SettingsWindowPlacement_PreservesDestinationMonitorAndClampsToWorkArea(
        string scenario,
        DisplayInfo[] displays,
        int currentLeft,
        int currentTop,
        int currentWidth,
        int currentHeight,
        string? preferredDevice,
        string expectedDevice)
    {
        Assert.False(string.IsNullOrEmpty(scenario));
        var (x, y, w, h, selected) = DisplaySelectionPolicy.CalculateSettingsWindowPlacement(
            displays,
            currentLeft,
            currentTop,
            currentWidth,
            currentHeight,
            preferredWidthDip: 780,
            preferredHeightDip: 560,
            minWidthDip: 640,
            minHeightDip: 440,
            preferredDeviceName: preferredDevice);

        Assert.Equal(expectedDevice, selected.DeviceName);
        Assert.True(x >= selected.EffectiveWorkLeft, $"{scenario}: x={x} < workLeft={selected.EffectiveWorkLeft}");
        Assert.True(y >= selected.EffectiveWorkTop, $"{scenario}: y={y} < workTop={selected.EffectiveWorkTop}");
        Assert.True(x + w <= selected.EffectiveWorkLeft + selected.EffectiveWorkWidth, $"{scenario}: right={x + w} > workRight");
        Assert.True(y + h <= selected.EffectiveWorkTop + selected.EffectiveWorkHeight, $"{scenario}: bottom={y + h} > workBottom");
    }

    [Fact]
    public void SettingsWindowPlacement_RepeatedDpiTransitions_AndReconnect_AreStable()
    {
        var primary = new DisplayInfo(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0, 0, 0, 1920, 1032);
        var secondary150 = new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 1.5, 1.5, 1920, 0, 1920, 0, 3840, 2088);
        var secondary200 = new DisplayInfo(@"\\.\DISPLAY2", false, 3840, 2160, 2.0, 2.0, 1920, 0, 1920, 0, 3840, 2064);

        var r1 = DisplaySelectionPolicy.CalculateSettingsWindowPlacement([primary, secondary150], 2100, 100, 1170, 840, 780, 560, 640, 440, @"\\.\DISPLAY2");
        var r2 = DisplaySelectionPolicy.CalculateSettingsWindowPlacement([primary, secondary200], r1.X, r1.Y, r1.Width, r1.Height, 780, 560, 640, 440, @"\\.\DISPLAY2");
        var r3 = DisplaySelectionPolicy.CalculateSettingsWindowPlacement([primary, secondary150], r2.X, r2.Y, r2.Width, r2.Height, 780, 560, 640, 440, @"\\.\DISPLAY2");

        Assert.Equal(@"\\.\DISPLAY2", r1.SelectedMonitor.DeviceName);
        Assert.Equal(@"\\.\DISPLAY2", r2.SelectedMonitor.DeviceName);
        Assert.Equal(@"\\.\DISPLAY2", r3.SelectedMonitor.DeviceName);
        Assert.Equal(r1.X, r3.X);
        Assert.Equal(r1.Y, r3.Y);

        // Preferred monitor disconnected -> fallback, then reconnected -> restored.
        var removed = DisplaySelectionPolicy.CalculateSettingsWindowPlacement([primary], r3.X, r3.Y, r3.Width, r3.Height, 780, 560, 640, 440, @"\\.\DISPLAY2");
        Assert.Equal(@"\\.\DISPLAY1", removed.SelectedMonitor.DeviceName);

        var reconnected = DisplaySelectionPolicy.CalculateSettingsWindowPlacement([primary, secondary150], 2100, 100, 1170, 840, 780, 560, 640, 440, @"\\.\DISPLAY2");
        Assert.Equal(@"\\.\DISPLAY2", reconnected.SelectedMonitor.DeviceName);
    }
}
