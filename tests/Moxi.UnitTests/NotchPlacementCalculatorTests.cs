using Moxi.Core.Platform;
using Xunit;

namespace Moxi.UnitTests;

public sealed class NotchPlacementCalculatorTests
{
    private static readonly DisplayInfo Primary100 = new(@"\\.\DISPLAY1", true, 1920, 1080, 1.0, 1.0, 0, 0);
    private static readonly DisplayInfo LeftNegative150 = new(@"\\.\DISPLAY2", false, 2880, 1800, 1.5, 1.5, -2880, 0);

    [Fact]
    public void SelectMonitor_PrefersNamedMonitorThenFallsBackToPrimary()
    {
        var displays = new[] { Primary100, LeftNegative150 };

        Assert.Equal(LeftNegative150, NotchPlacementCalculator.SelectMonitor(displays, @"\\.\DISPLAY2"));
        Assert.Equal(Primary100, NotchPlacementCalculator.SelectMonitor(displays, @"\\.\MISSING"));
        Assert.Equal(Primary100, NotchPlacementCalculator.SelectMonitor(displays));
        Assert.Null(NotchPlacementCalculator.SelectMonitor([]));
    }

    [Fact]
    public void CalculateTopCenter_HandlesPrimaryDisplay()
    {
        var placement = NotchPlacementCalculator.CalculateTopCenter(Primary100, 440, 240);

        Assert.Equal(740, placement.Left);
        Assert.Equal(0, placement.Top);
        Assert.Equal(440, placement.Width);
        Assert.Equal(240, placement.Height);
    }

    [Fact]
    public void CalculateTopCenter_HandlesNegativeCoordinatesAndMixedDpi()
    {
        // -2880 / 1.5 = -1920 DIP left, 2880 / 1.5 = 1920 DIP width -> center = -1920 + (1920 - 440) / 2 = -1180
        var placement = NotchPlacementCalculator.CalculateTopCenter(LeftNegative150, 440, 240);

        Assert.Equal(-1180, placement.Left);
        Assert.Equal(0, placement.Top);
    }

    [Fact]
    public void DpiConversions_RoundTripAccurately()
    {
        var dip = NotchPlacementCalculator.PhysicalToDip(384, 1.5);
        var px = NotchPlacementCalculator.DipToPhysical(dip, 1.5);

        Assert.Equal(256, dip);
        Assert.Equal(384, px);
    }
}
