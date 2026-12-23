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
}
