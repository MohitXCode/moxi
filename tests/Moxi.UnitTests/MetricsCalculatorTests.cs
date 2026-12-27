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

    [Fact]
    public void AggregateNetwork_HandlesBaselineMultipleAdaptersResetsRemovalAndAddition()
    {
        var elapsed = TimeSpan.FromSeconds(1.5);
        var empty = new Dictionary<string, (ulong, ulong)>();

        // Disconnected
        Assert.Equal(MetricStatus.Unavailable, MetricsCalculator.AggregateNetwork(empty, empty, elapsed).Status);

        // First sample (no baseline)
        var t0 = new Dictionary<string, (ulong, ulong)>
        {
            ["eth0"] = (1000, 500),
            ["wlan0"] = (2000, 1000),
        };
        var first = MetricsCalculator.AggregateNetwork(empty, t0, TimeSpan.Zero);
        Assert.Equal(MetricStatus.Pending, first.Status);
        Assert.Equal(2, first.ActiveAdapterCount);

        // Second sample: both adapters active -> sums deltas
        var t1 = new Dictionary<string, (ulong, ulong)>
        {
            ["eth0"] = (2500, 1250),  // +1500 rx, +750 tx -> 1000, 500 B/s
            ["wlan0"] = (5000, 2500), // +3000 rx, +1500 tx -> 2000, 1000 B/s
        };
        var second = MetricsCalculator.AggregateNetwork(t0, t1, elapsed);
        Assert.Equal(MetricStatus.Available, second.Status);
        Assert.Equal(3000.0, second.DownloadBytesPerSec!.Value, precision: 2);
        Assert.Equal(1500.0, second.UploadBytesPerSec!.Value, precision: 2);

        // Adapter removal + counter reset on remaining adapter + brand new adapter -> pending (no spike!)
        var t2 = new Dictionary<string, (ulong, ulong)>
        {
            ["eth0"] = (100, 50), // reset
            ["usb0"] = (9000, 4000), // newly added
        };
        var third = MetricsCalculator.AggregateNetwork(t1, t2, elapsed);
        Assert.Equal(MetricStatus.Pending, third.Status);
    }

    [Fact]
    public void AdvanceDiskBaseline_And_ShouldSample_BehaveDeterministically()
    {
        var hasBaseline = false;
        Assert.False(MetricsCalculator.AdvanceDiskBaseline(ref hasBaseline));
        Assert.True(hasBaseline);
        Assert.True(MetricsCalculator.AdvanceDiskBaseline(ref hasBaseline));

        Assert.True(SystemMonitorOptions.ShouldSample(true, true, true, true, false));
        Assert.False(SystemMonitorOptions.ShouldSample(false, true, true, true, false));
        Assert.False(SystemMonitorOptions.ShouldSample(true, false, true, true, false));
        Assert.False(SystemMonitorOptions.ShouldSample(true, true, false, true, false));
        Assert.False(SystemMonitorOptions.ShouldSample(true, true, true, false, false));
        Assert.False(SystemMonitorOptions.ShouldSample(true, true, true, true, true));
    }

    [Fact]
    public void InterpretPowerStatus_HandlesCombinedNoBatteryFlag()
    {
        // BatteryFlag with bit 128 set alongside another flag still indicates no system battery.
        var absent = MetricsCalculator.InterpretPowerStatus(1, 128 | 1, 255);
        Assert.False(absent.IsPresent);
        Assert.Equal(BatteryChargeState.NoBattery, absent.ChargeState);
    }

    [Fact]
    public void CalculateCpuPercent_RejectsKernelUserOverflowAndIdleAboveKernel()
    {
        Assert.Null(MetricsCalculator.CalculateCpuPercent(0, 0, 0, 0, ulong.MaxValue, 1));
        Assert.Null(MetricsCalculator.CalculateCpuPercent(0, 0, 0, 100, 50, 100));
    }

    [Fact]
    public void FormatRate_And_CalculateRate_HandleBoundariesAndInvalidInputs()
    {
        Assert.Equal("—", MetricsCalculator.FormatRate(double.NaN));
        Assert.Equal("—", MetricsCalculator.FormatRate(double.PositiveInfinity));
        Assert.Equal("—", MetricsCalculator.FormatRate(-1));
        Assert.Equal("0 B/s", MetricsCalculator.FormatRate(0));
        Assert.Equal("512 B/s", MetricsCalculator.FormatRate(512));
        Assert.Equal("1.5 KB/s", MetricsCalculator.FormatRate(1_500));
        Assert.Equal("250 KB/s", MetricsCalculator.FormatRate(250_000));
        Assert.Equal("2.5 MB/s", MetricsCalculator.FormatRate(2_500_000));
        Assert.Equal("1.2 GB/s", MetricsCalculator.FormatRate(1_200_000_000));

        Assert.Null(MetricsCalculator.CalculateRateBytesPerSec(100, 50, TimeSpan.FromSeconds(1)));
        Assert.Null(MetricsCalculator.CalculateRateBytesPerSec(0, 100, TimeSpan.Zero));
        Assert.Null(MetricsCalculator.CalculateRateBytesPerSec(0, 100, TimeSpan.FromTicks(-1)));
    }
}
