namespace Moxi.Core.Monitoring;

public enum MetricStatus
{
    Pending,
    Available,
    Unavailable,
    Error,
}

public enum BatteryChargeState
{
    NoBattery,
    Unknown,
    Charging,
    Discharging,
    PluggedIn,
}

public sealed record CpuMetric(
    MetricStatus Status,
    double? UsagePercent = null,
    bool IsMultiGroupSystem = false)
{
    public static readonly CpuMetric Pending = new(MetricStatus.Pending);
    public static readonly CpuMetric Unavailable = new(MetricStatus.Unavailable);
    public static readonly CpuMetric Error = new(MetricStatus.Error);
}

public sealed record MemoryMetric(
    MetricStatus Status,
    ulong? UsedBytes = null,
    ulong? TotalBytes = null,
    double? UsagePercent = null)
{
    public static readonly MemoryMetric Pending = new(MetricStatus.Pending);
    public static readonly MemoryMetric Unavailable = new(MetricStatus.Unavailable);
    public static readonly MemoryMetric Error = new(MetricStatus.Error);
}

public sealed record NetworkMetric(
    MetricStatus Status,
    double? DownloadBytesPerSec = null,
    double? UploadBytesPerSec = null,
    int ActiveAdapterCount = 0)
{
    public static readonly NetworkMetric Pending = new(MetricStatus.Pending);
    public static readonly NetworkMetric Unavailable = new(MetricStatus.Unavailable);
    public static readonly NetworkMetric Error = new(MetricStatus.Error);
}

public sealed record DiskMetric(
    MetricStatus Status,
    double? ReadBytesPerSec = null,
    double? WriteBytesPerSec = null)
{
    public static readonly DiskMetric Pending = new(MetricStatus.Pending);
    public static readonly DiskMetric Unavailable = new(MetricStatus.Unavailable);
    public static readonly DiskMetric Error = new(MetricStatus.Error);
}

public sealed record BatteryMetric(
    MetricStatus Status,
    bool IsPresent,
    BatteryChargeState ChargeState,
    int? Percent = null)
{
    public static readonly BatteryMetric Pending = new(MetricStatus.Pending, IsPresent: false, BatteryChargeState.Unknown);
    public static readonly BatteryMetric Absent = new(MetricStatus.Unavailable, IsPresent: false, BatteryChargeState.NoBattery);
    public static readonly BatteryMetric Error = new(MetricStatus.Error, IsPresent: false, BatteryChargeState.Unknown);
}

/// <summary>
/// Immutable point-in-time system resource overview snapshot.
/// Contains zero personal identifiers, IP/MAC addresses, network names, or process data.
/// </summary>
public sealed record SystemMetricsSnapshot(
    CpuMetric Cpu,
    MemoryMetric Memory,
    NetworkMetric Network,
    DiskMetric Disk,
    BatteryMetric Battery,
    DateTimeOffset SampledAtUtc)
{
    public static SystemMetricsSnapshot CreatePending(DateTimeOffset timestamp) => new(
        CpuMetric.Pending,
        MemoryMetric.Pending,
        NetworkMetric.Pending,
        DiskMetric.Pending,
        BatteryMetric.Pending,
        timestamp);
}
