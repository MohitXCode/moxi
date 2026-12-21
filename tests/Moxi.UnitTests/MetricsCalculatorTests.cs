using Moxi.Core.Monitoring;
using Xunit;

namespace Moxi.UnitTests;

public sealed class MetricsCalculatorTests
{
    [Fact]
    public void CalculateCpuPercent_ComputesAccurateDelta_WhereKernelIncludesIdle()
    {
        // idle delta = 75, kernel delta = 85 (includes 75 idle -> 10 busy kernel), user delta = 15.
        // total = 100, busy = 25 -> 25%.
        var pct = MetricsCalculator.CalculateCpuPercent(
            prevIdle: 1000, prevKernel: 2000, prevUser: 500,
            currIdle: 1075, currKernel: 2085, currUser: 515);

        Assert.NotNull(pct);
        Assert.Equal(25.0, pct.Value, precision: 3);
    }

    [Fact]
    public void CalculateCpuPercent_ReturnsNull_OnCounterResetZeroDeltaOrUnderflow()
    {
        Assert.Null(MetricsCalculator.CalculateCpuPercent(100, 200, 50, 99, 210, 60));   // idle reset
        Assert.Null(MetricsCalculator.CalculateCpuPercent(100, 200, 50, 100, 200, 50));  // zero total delta
        Assert.Null(MetricsCalculator.CalculateCpuPercent(100, 200, 50, 130, 210, 55));  // idle > total
    }

    [Fact]
    public void CalculateMemory_ComputesUsedAndPercent_AndRejectsInvalidValues()
    {
        var total = 16UL * 1024 * 1024 * 1024;
        var avail = 4UL * 1024 * 1024 * 1024;

        var metric = MetricsCalculator.CalculateMemory(total, avail);
        Assert.Equal(MetricStatus.Available, metric.Status);
        Assert.Equal(total - avail, metric.UsedBytes);
        Assert.Equal(75.0, metric.UsagePercent!.Value, precision: 2);

        Assert.Equal(MetricStatus.Unavailable, MetricsCalculator.CalculateMemory(0, 0).Status);
        Assert.Equal(MetricStatus.Unavailable, MetricsCalculator.CalculateMemory(100, 150).Status);
    }

    [Fact]
    public void CalculateRateBytesPerSec_HandlesValidResetAndZeroElapsed()
    {
        var rate = MetricsCalculator.CalculateRateBytesPerSec(1000, 2500, TimeSpan.FromSeconds(1.5));
        Assert.NotNull(rate);
        Assert.Equal(1000.0, rate.Value, precision: 3);

        Assert.Null(MetricsCalculator.CalculateRateBytesPerSec(2500, 1000, TimeSpan.FromSeconds(1))); // counter reset
        Assert.Null(MetricsCalculator.CalculateRateBytesPerSec(1000, 2000, TimeSpan.Zero));            // invalid elapsed
        Assert.Null(MetricsCalculator.CalculateRateBytesPerSec(1000, 2000, TimeSpan.FromSeconds(-1)));
    }

    [Theory]
    [InlineData(1, 128, 255, false, BatteryChargeState.NoBattery, null)]
    [InlineData(1, 255, 255, false, BatteryChargeState.PluggedIn, null)]
    [InlineData(0, 255, 255, false, BatteryChargeState.Unknown, null)]
    [InlineData(1, 8, 86, true, BatteryChargeState.Charging, 86)]
    [InlineData(1, 1, 100, true, BatteryChargeState.PluggedIn, 100)]
    [InlineData(0, 2, 64, true, BatteryChargeState.Discharging, 64)]
    [InlineData(1, 1, 255, true, BatteryChargeState.PluggedIn, null)] // Unknown percent, battery present
    public void InterpretPowerStatus_DistinguishesDesktopLaptopAndUnknownStates(
        byte ac,
        byte flag,
        byte percent,
        bool expectedPresent,
        BatteryChargeState expectedState,
        int? expectedPercent)
    {
        var result = MetricsCalculator.InterpretPowerStatus(ac, flag, percent);
        Assert.Equal(expectedPresent, result.IsPresent);
        Assert.Equal(expectedState, result.ChargeState);
        Assert.Equal(expectedPercent, result.Percent);
    }

    [Fact]
    public void Formatters_UseDecimalThroughputAndBinaryGiB()
    {
        Assert.Equal("—", MetricsCalculator.FormatRate(null));
        Assert.Equal("—", MetricsCalculator.FormatRate(-1));
        Assert.Equal("500 B/s", MetricsCalculator.FormatRate(500));
        Assert.Equal("620 KB/s", MetricsCalculator.FormatRate(620_000));
        Assert.Equal("12.4 MB/s", MetricsCalculator.FormatRate(12_400_000));
        Assert.Equal("1.5 GB/s", MetricsCalculator.FormatRate(1_500_000_000));
        Assert.Equal("9.3 / 16 GiB", MetricsCalculator.FormatMemoryGiB(
            (ulong)(9.3 * MetricsCalculator.BytesPerGiB),
            (ulong)(16.0 * MetricsCalculator.BytesPerGiB)));
        Assert.Equal("—", MetricsCalculator.FormatPercent(null));
        Assert.Equal("24%", MetricsCalculator.FormatPercent(24.2));
    }
}
