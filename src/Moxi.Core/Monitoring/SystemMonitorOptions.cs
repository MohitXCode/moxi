namespace Moxi.Core.Monitoring;

/// <summary>
/// Configuration defaults for Moxi's lightweight System Monitor widget.
/// </summary>
public static class SystemMonitorOptions
{
    /// <summary>Default sampling interval while System Monitor is actively visible.</summary>
    public static readonly TimeSpan DefaultSamplingInterval = TimeSpan.FromMilliseconds(1500);

    public const double WarningThresholdPercent = 75.0;
    public const double CriticalThresholdPercent = 90.0;
    public const int LowBatteryThresholdPercent = 20;
}
