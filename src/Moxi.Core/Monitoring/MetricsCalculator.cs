using System.Globalization;

namespace Moxi.Core.Monitoring;

/// <summary>
/// Pure, deterministic calculations and formatters for CPU deltas, physical memory,
/// throughput rates, and battery status flags.
/// </summary>
public static class MetricsCalculator
{
    public const double BytesPerKiB = 1024.0;
    public const double BytesPerMiB = 1024.0 * 1024.0;
    public const double BytesPerGiB = 1024.0 * 1024.0 * 1024.0;

    public const double BytesPerKB = 1000.0;
    public const double BytesPerMB = 1000.0 * 1000.0;
    public const double BytesPerGB = 1000.0 * 1000.0 * 1000.0;

    /// <summary>
    /// Computes CPU usage from Win32 <c>GetSystemTimes</c> deltas where <c>kernel</c> includes <c>idle</c>.
    /// Returns <see langword="null"/> on counter reset, underflow, or zero total delta.
    /// </summary>
    public static double? CalculateCpuPercent(
        ulong prevIdle,
        ulong prevKernel,
        ulong prevUser,
        ulong currIdle,
        ulong currKernel,
        ulong currUser)
    {
        if (currIdle < prevIdle || currKernel < prevKernel || currUser < prevUser)
        {
            return null;
        }

        var idleDelta = currIdle - prevIdle;
        var kernelDelta = currKernel - prevKernel;
        var userDelta = currUser - prevUser;
        if (kernelDelta > ulong.MaxValue - userDelta || idleDelta > kernelDelta)
        {
            return null;
        }

        var totalDelta = kernelDelta + userDelta;

        if (totalDelta == 0 || idleDelta > totalDelta)
        {
            return null;
        }

        var busyDelta = totalDelta - idleDelta;
        var percent = (busyDelta / (double)totalDelta) * 100.0;
        return Math.Clamp(percent, 0.0, 100.0);
    }

    public static MemoryMetric CalculateMemory(ulong totalBytes, ulong availableBytes)
    {
        if (totalBytes == 0 || availableBytes > totalBytes)
        {
            return MemoryMetric.Unavailable;
        }

        var usedBytes = totalBytes - availableBytes;
        var percent = Math.Clamp((usedBytes / (double)totalBytes) * 100.0, 0.0, 100.0);
        return new MemoryMetric(MetricStatus.Available, usedBytes, totalBytes, percent);
    }

    /// <summary>
    /// Computes a non-negative byte throughput rate over a positive monotonic elapsed interval.
    /// Returns <see langword="null"/> on counter reset or invalid interval.
    /// </summary>
    public static double? CalculateRateBytesPerSec(ulong previousBytes, ulong currentBytes, TimeSpan elapsed)
    {
        if (elapsed <= TimeSpan.Zero || currentBytes < previousBytes)
        {
            return null;
        }

        var delta = currentBytes - previousBytes;
        var rate = delta / elapsed.TotalSeconds;
        return double.IsFinite(rate) ? rate : null;
    }

    public static NetworkMetric AggregateNetwork(
        IReadOnlyDictionary<string, (ulong Received, ulong Sent)> previous,
        Dictionary<string, (ulong Received, ulong Sent)> current,
        TimeSpan elapsed)
    {
        if (current.Count == 0)
        {
            return NetworkMetric.Unavailable;
        }

        double down = 0;
        double up = 0;
        var measured = false;
        foreach (var (id, counters) in current)
        {
            if (previous.TryGetValue(id, out var last)
                && CalculateRateBytesPerSec(last.Received, counters.Received, elapsed) is double rx
                && CalculateRateBytesPerSec(last.Sent, counters.Sent, elapsed) is double tx)
            {
                measured = true;
                down += rx;
                up += tx;
            }
        }

        return measured
            ? new NetworkMetric(MetricStatus.Available, down, up, current.Count)
            : new NetworkMetric(MetricStatus.Pending, null, null, current.Count);
    }

    public static bool AdvanceDiskBaseline(ref bool hasBaseline)
    {
        var ready = hasBaseline;
        hasBaseline = true;
        return ready;
    }

    /// <summary>
    /// Interprets Win32 <c>SYSTEM_POWER_STATUS</c> fields conservatively.
    /// <c>batteryLifePercent == 255</c> denotes unknown percentage rather than absent battery.
    /// </summary>
    public static BatteryMetric InterpretPowerStatus(byte acLineStatus, byte batteryFlag, byte batteryLifePercent)
    {
        // 255 = unknown status; 128 = no system battery.
        if (batteryFlag != 255 && (batteryFlag & 128) != 0)
        {
            return BatteryMetric.Absent;
        }

        if (batteryFlag == 255 && batteryLifePercent == 255)
        {
            var unknownState = acLineStatus == 1 ? BatteryChargeState.PluggedIn : BatteryChargeState.Unknown;
            return new BatteryMetric(MetricStatus.Unavailable, IsPresent: false, unknownState, Percent: null);
        }

        int? percent = batteryLifePercent <= 100 ? batteryLifePercent : null;
        var isCharging = batteryFlag != 255 && (batteryFlag & 8) != 0;

        BatteryChargeState state;
        if (isCharging)
        {
            state = BatteryChargeState.Charging;
        }
        else if (acLineStatus == 1)
        {
            state = BatteryChargeState.PluggedIn;
        }
        else if (acLineStatus == 0)
        {
            state = BatteryChargeState.Discharging;
        }
        else
        {
            state = BatteryChargeState.Unknown;
        }

        return new BatteryMetric(MetricStatus.Available, IsPresent: true, state, percent);
    }

    /// <summary>
    /// Formats decimal throughput rates (B/s, KB/s, MB/s, GB/s).
    /// </summary>
    public static string FormatRate(double? bytesPerSec)
    {
        if (bytesPerSec is null || double.IsNaN(bytesPerSec.Value) || double.IsInfinity(bytesPerSec.Value) || bytesPerSec.Value < 0)
        {
            return "—";
        }

        var v = bytesPerSec.Value;
        if (v >= BytesPerGB)
        {
            return $"{v / BytesPerGB:0.0} GB/s";
        }

        if (v >= BytesPerMB)
        {
            return $"{v / BytesPerMB:0.0} MB/s";
        }

        if (v >= BytesPerKB)
        {
            return v >= 100 * BytesPerKB
                ? $"{v / BytesPerKB:0} KB/s"
                : $"{v / BytesPerKB:0.0} KB/s";
        }

        return $"{v:0} B/s";
    }

    /// <summary>
    /// Formats binary physical memory sizes in GiB (e.g. "9.3 / 16.0 GiB") to avoid GB/GiB ambiguity.
    /// </summary>
    public static string FormatMemoryGiB(ulong? usedBytes, ulong? totalBytes)
    {
        if (usedBytes is null || totalBytes is null || totalBytes.Value == 0)
        {
            return "—";
        }

        var usedGiB = usedBytes.Value / BytesPerGiB;
        var totalGiB = totalBytes.Value / BytesPerGiB;
        var totalFormat = totalGiB >= 10 && Math.Abs(totalGiB - Math.Round(totalGiB)) < 0.05 ? "0" : "0.0";
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:0.0} / {1} GiB",
            usedGiB,
            totalGiB.ToString(totalFormat, CultureInfo.InvariantCulture));
    }

    public static string FormatPercent(double? percent)
    {
        if (percent is null || double.IsNaN(percent.Value) || double.IsInfinity(percent.Value))
        {
            return "—";
        }

        return $"{Math.Round(Math.Clamp(percent.Value, 0.0, 100.0)):0}%";
    }
}
