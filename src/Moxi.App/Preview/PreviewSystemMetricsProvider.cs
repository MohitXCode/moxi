#if DEBUG
using Moxi.Core.Monitoring;

namespace Moxi.App.Preview;

/// <summary>
/// Deterministic synthetic metrics provider used exclusively in DEBUG screenshot previews.
/// </summary>
public sealed class PreviewSystemMetricsProvider : ISystemMetricsProvider
{
    private readonly SystemMetricsSnapshot _snapshot;

    public PreviewSystemMetricsProvider(string? scenario)
    {
        _snapshot = CreateScenario(scenario);
    }

    public void ResetBaselines()
    {
    }

    public SystemMetricsSnapshot Sample() => _snapshot;

    public void Dispose()
    {
    }

    public static SystemMetricsSnapshot CreateScenario(string? scenario)
    {
        var now = DateTimeOffset.UtcNow;
        var mem16 = (ulong)(16.0 * MetricsCalculator.BytesPerGiB);
        var memUsed = (ulong)(9.3 * MetricsCalculator.BytesPerGiB);
        var memHigh = (ulong)(14.9 * MetricsCalculator.BytesPerGiB);

        return (scenario?.Trim().ToLowerInvariant()) switch
        {
            "laptop-charging" => new(
                new CpuMetric(MetricStatus.Available, 24),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 12.4 * 1_000_000, 1.2 * 1_000_000, 1),
                new DiskMetric(MetricStatus.Available, 4.3 * 1_000_000, 620 * 1_000),
                new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Charging, 86),
                now),
            "laptop-discharging" => new(
                new CpuMetric(MetricStatus.Available, 18),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 2.1 * 1_000_000, 340 * 1_000, 1),
                new DiskMetric(MetricStatus.Available, 1.1 * 1_000_000, 210 * 1_000),
                new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Discharging, 64),
                now),
            "low-battery" => new(
                new CpuMetric(MetricStatus.Available, 22),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 850 * 1_000, 120 * 1_000, 1),
                new DiskMetric(MetricStatus.Available, 540 * 1_000, 95 * 1_000),
                new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Discharging, 14),
                now),
            "high-cpu" => new(
                new CpuMetric(MetricStatus.Available, 94),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 6.2 * 1_000_000, 800 * 1_000, 1),
                new DiskMetric(MetricStatus.Available, 18.5 * 1_000_000, 9.2 * 1_000_000),
                BatteryMetric.Absent,
                now),
            "high-memory" => new(
                new CpuMetric(MetricStatus.Available, 41),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memHigh),
                new NetworkMetric(MetricStatus.Available, 1.4 * 1_000_000, 250 * 1_000, 1),
                new DiskMetric(MetricStatus.Available, 42.1 * 1_000_000, 31.4 * 1_000_000),
                BatteryMetric.Absent,
                now),
            "network-disconnected" => new(
                new CpuMetric(MetricStatus.Available, 8),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Unavailable, null, null, 0),
                new DiskMetric(MetricStatus.Available, 320 * 1_000, 48 * 1_000),
                BatteryMetric.Absent,
                now),
            "disk-unavailable" => new(
                new CpuMetric(MetricStatus.Available, 15),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 3.8 * 1_000_000, 410 * 1_000, 1),
                DiskMetric.Unavailable,
                BatteryMetric.Absent,
                now),
            "battery-unknown" => new(
                new CpuMetric(MetricStatus.Available, 19),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 1.2 * 1_000_000, 220 * 1_000, 1),
                new DiskMetric(MetricStatus.Available, 800 * 1_000, 150 * 1_000),
                new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.PluggedIn, null),
                now),
            "active-network" => CreateScenario("desktop") with
            {
                Network = new NetworkMetric(MetricStatus.Available, 125_600_000, 25_500_000, 2),
            },
            "high-disk" => CreateScenario("desktop") with
            {
                Disk = new DiskMetric(MetricStatus.Available, 2_400_000_000, 1_200_000_000),
            },
            "loading" => SystemMetricsSnapshot.CreatePending(now),
            _ => new(
                new CpuMetric(MetricStatus.Available, 24),
                MetricsCalculator.CalculateMemory(mem16, mem16 - memUsed),
                new NetworkMetric(MetricStatus.Available, 12.4 * 1_000_000, 1.2 * 1_000_000, 1),
                new DiskMetric(MetricStatus.Available, 4.3 * 1_000_000, 620 * 1_000),
                BatteryMetric.Absent,
                now),
        };
    }
}
#endif
