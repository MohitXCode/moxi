using CommunityToolkit.Mvvm.ComponentModel;
using Moxi.Core.Monitoring;

namespace Moxi.App.ViewModels;

public enum MonitorSeverity
{
    Normal,
    Warning,
    Critical,
    Unavailable,
}

/// <summary>
/// View model for the lightweight System Monitor widget.
/// Sampling runs strictly while active (selected, expanded, visible, display on, system awake)
/// on a single non-overlapping background loop, stopping and resetting baselines immediately on exit.
/// </summary>
public sealed partial class SystemMonitorViewModel : ObservableObject, IDisposable
{

    private readonly ISystemMetricsProvider _provider;
    private readonly TimeSpan _samplingInterval;
    private readonly Action<Action> _uiDispatch;
    private readonly object _lifecycleSync = new();

    private CancellationTokenSource? _samplingCts;
    private Task _samplingTask = Task.CompletedTask;
    private long _generation;
    private int _isActive;
    private int _disposed;

    [ObservableProperty]
    private string _cpuPercentText = "—";

    [ObservableProperty]
    private double _cpuPercentValue;

    [ObservableProperty]
    private string _cpuSubtitleText = "System total";

    [ObservableProperty]
    private MonitorSeverity _cpuSeverity = MonitorSeverity.Unavailable;

    [ObservableProperty]
    private string _cpuAccessibleName = "CPU utilization: Sampling";

    [ObservableProperty]
    private string _memoryPercentText = "—";

    [ObservableProperty]
    private double _memoryPercentValue;

    [ObservableProperty]
    private string _memoryDetailText = "Physical RAM";

    [ObservableProperty]
    private MonitorSeverity _memorySeverity = MonitorSeverity.Unavailable;

    [ObservableProperty]
    private string _memoryAccessibleName = "Physical memory utilization: Sampling";

    [ObservableProperty]
    private bool _hasBattery;

    [ObservableProperty]
    private bool _isBatteryCharging;

    [ObservableProperty]
    private string _batteryPercentText = "—";

    [ObservableProperty]
    private double _batteryPercentValue;

    [ObservableProperty]
    private string _batteryStatusText = string.Empty;

    [ObservableProperty]
    private MonitorSeverity _batterySeverity = MonitorSeverity.Unavailable;

    [ObservableProperty]
    private string _batteryAccessibleName = "Battery: Unavailable";

    [ObservableProperty]
    private string _networkDownText = "—";

    [ObservableProperty]
    private string _networkUpText = "—";

    [ObservableProperty]
    private string _networkStatusText = "Throughput";

    [ObservableProperty]
    private string _networkDownAccessibleName = "Network download: Sampling";

    [ObservableProperty]
    private string _networkUpAccessibleName = "Network upload: Sampling";

    [ObservableProperty]
    private string _diskReadText = "—";

    [ObservableProperty]
    private string _diskWriteText = "—";

    [ObservableProperty]
    private string _diskStatusText = "Activity";

    [ObservableProperty]
    private string _diskReadAccessibleName = "Disk read: Sampling";

    [ObservableProperty]
    private string _diskWriteAccessibleName = "Disk write: Sampling";

    [ObservableProperty]
    private bool _isLoading = true;

    public SystemMonitorViewModel(
        ISystemMetricsProvider provider,
        TimeSpan? samplingInterval = null,
        Action<Action>? uiDispatch = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        _samplingInterval = samplingInterval is { } interval && interval > TimeSpan.Zero
            ? interval
            : SystemMonitorOptions.DefaultSamplingInterval;
        _uiDispatch = uiDispatch ?? DefaultUiDispatch;
    }

    public bool IsSamplingActive => Volatile.Read(ref _isActive) == 1;

    /// <summary>
    /// Enables or disables sampling based on combined widget visibility/power gates.
    /// Safe to call repeatedly with the same state.
    /// </summary>
    public void SetActive(bool active)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        lock (_lifecycleSync)
        {
            if (_disposed != 0 || active == IsSamplingActive)
            {
                return;
            }

            Volatile.Write(ref _isActive, active ? 1 : 0);
            var generation = Interlocked.Increment(ref _generation);
            if (!active)
            {
                var stopping = _samplingCts!;
                stopping.Cancel();
                _ = _samplingTask.ContinueWith(_ => stopping.Dispose(), TaskScheduler.Default);
                _samplingCts = null;
                return;
            }

            ApplySnapshot(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow));
            var previous = _samplingTask;
            var cts = new CancellationTokenSource();
            _samplingCts = cts;
            // Only the worker touches native resources, even during rapid reactivation.
            _samplingTask = Task.Run(async () =>
            {
                await previous.ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    await RunSamplingLoopAsync(generation, cts.Token).ConfigureAwait(false);
                }
            });
        }
    }

    /// <summary>
    /// Applies a snapshot directly (used by deterministic tests and DEBUG preview scenarios).
    /// </summary>
    public void ApplySnapshot(SystemMetricsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // CPU
        var cpuPct = snapshot.Cpu.Status == MetricStatus.Available
            ? NormalizePercent(snapshot.Cpu.UsagePercent)
            : null;
        CpuPercentText = cpuPct is double validCpu
            ? MetricsCalculator.FormatPercent(validCpu)
            : "—";
        CpuPercentValue = cpuPct ?? 0;
        CpuSeverity = cpuPct is double cpuSevPct
            ? ResolveSeverity(cpuSevPct)
            : MonitorSeverity.Unavailable;
        CpuSubtitleText = snapshot.Cpu.Status switch
        {
            MetricStatus.Pending => "Sampling…",
            MetricStatus.Unavailable => "Unavailable",
            MetricStatus.Error => "Read failed",
            _ when cpuPct is null => "Unavailable",
            _ => snapshot.Cpu.IsMultiGroupSystem ? "Single group" : "System total",
        };
        CpuAccessibleName = $"CPU utilization: {CpuPercentText}, {AppendSeverityCue(CpuSubtitleText, CpuSeverity)}";

        // Physical Memory
        var memPct = snapshot.Memory.Status == MetricStatus.Available
            ? NormalizePercent(snapshot.Memory.UsagePercent)
            : null;
        MemoryPercentText = memPct is double validMem
            ? MetricsCalculator.FormatPercent(validMem)
            : "—";
        MemoryPercentValue = memPct ?? 0;
        MemorySeverity = memPct is double memSevPct
            ? ResolveSeverity(memSevPct)
            : MonitorSeverity.Unavailable;
        MemoryDetailText = snapshot.Memory.Status switch
        {
            MetricStatus.Available when memPct is not null => MetricsCalculator.FormatMemoryGiB(snapshot.Memory.UsedBytes, snapshot.Memory.TotalBytes),
            MetricStatus.Pending => "Sampling…",
            MetricStatus.Unavailable or MetricStatus.Available => "Unavailable",
            _ => "Read failed",
        };
        MemoryAccessibleName = $"Physical memory utilization: {MemoryPercentText}, {AppendSeverityCue(MemoryDetailText, MemorySeverity)}";

        // Battery (hidden on desktops without a system battery)
        HasBattery = snapshot.Battery.IsPresent;
        if (snapshot.Battery.IsPresent)
        {
            IsBatteryCharging = snapshot.Battery.ChargeState == BatteryChargeState.Charging;
            var batPct = snapshot.Battery.Percent is int rawPct ? Math.Clamp(rawPct, 0, 100) : (int?)null;
            BatteryPercentText = batPct is int pct ? $"{pct}%" : "—";
            BatteryPercentValue = batPct ?? 0;
            var isLowBattery = batPct is <= SystemMonitorOptions.LowBatteryThresholdPercent
                && snapshot.Battery.ChargeState == BatteryChargeState.Discharging;
            BatteryStatusText = isLowBattery
                ? "Low battery"
                : snapshot.Battery.ChargeState switch
                {
                    BatteryChargeState.Charging => "Charging",
                    BatteryChargeState.PluggedIn => "Plugged in",
                    BatteryChargeState.Discharging => "On battery",
                    _ => "Unknown",
                };
            BatterySeverity = batPct is null
                ? MonitorSeverity.Unavailable
                : (batPct <= SystemMonitorOptions.LowBatteryThresholdPercent
                    && snapshot.Battery.ChargeState != BatteryChargeState.Charging
                    ? MonitorSeverity.Warning
                    : MonitorSeverity.Normal);
            BatteryAccessibleName = $"Battery: {BatteryPercentText}, {BatteryStatusText}";
        }
        else
        {
            IsBatteryCharging = false;
            BatteryPercentText = "—";
            BatteryPercentValue = 0;
            BatteryStatusText = string.Empty;
            BatterySeverity = MonitorSeverity.Unavailable;
            BatteryAccessibleName = "Battery: Not present";
        }

        // Network throughput
        var netDown = snapshot.Network.Status == MetricStatus.Available
            ? NormalizeRate(snapshot.Network.DownloadBytesPerSec)
            : null;
        var netUp = snapshot.Network.Status == MetricStatus.Available
            ? NormalizeRate(snapshot.Network.UploadBytesPerSec)
            : null;
        NetworkDownText = netDown is double dn ? MetricsCalculator.FormatRate(dn) : "—";
        NetworkUpText = netUp is double up ? MetricsCalculator.FormatRate(up) : "—";
        NetworkStatusText = snapshot.Network.Status switch
        {
            MetricStatus.Pending => "Baseline…",
            MetricStatus.Unavailable => "Disconnected",
            MetricStatus.Error => "Unavailable",
            _ => "Throughput",
        };
        NetworkDownAccessibleName = $"Network download: {NetworkDownText}, {NetworkStatusText}";
        NetworkUpAccessibleName = $"Network upload: {NetworkUpText}, {NetworkStatusText}";

        // Disk activity
        var diskR = snapshot.Disk.Status == MetricStatus.Available
            ? NormalizeRate(snapshot.Disk.ReadBytesPerSec)
            : null;
        var diskW = snapshot.Disk.Status == MetricStatus.Available
            ? NormalizeRate(snapshot.Disk.WriteBytesPerSec)
            : null;
        DiskReadText = diskR is double dr ? MetricsCalculator.FormatRate(dr) : "—";
        DiskWriteText = diskW is double dw ? MetricsCalculator.FormatRate(dw) : "—";
        DiskStatusText = snapshot.Disk.Status switch
        {
            MetricStatus.Pending => "Baseline…",
            MetricStatus.Unavailable => "Unavailable",
            MetricStatus.Error => "Read failed",
            _ => "Activity",
        };
        DiskReadAccessibleName = $"Disk read: {DiskReadText}, {DiskStatusText}";
        DiskWriteAccessibleName = $"Disk write: {DiskWriteText}, {DiskStatusText}";

        IsLoading = snapshot.Cpu.Status == MetricStatus.Pending
            && snapshot.Memory.Status == MetricStatus.Pending;
    }

    private async Task RunSamplingLoopAsync(long generation, CancellationToken token)
    {
        try
        {
            _provider.ResetBaselines();
            using var timer = new PeriodicTimer(_samplingInterval);
            while (!token.IsCancellationRequested)
            {
                SystemMetricsSnapshot snapshot;
                try
                {
                    snapshot = _provider.Sample();
                }
                catch (Exception)
                {
                    snapshot = new(CpuMetric.Error, MemoryMetric.Error, NetworkMetric.Error,
                        DiskMetric.Error, BatteryMetric.Error, DateTimeOffset.UtcNow);
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                _uiDispatch(() =>
                {
                    if (Volatile.Read(ref _disposed) == 0
                        && Volatile.Read(ref _generation) == generation
                        && IsSamplingActive)
                    {
                        ApplySnapshot(snapshot);
                    }
                });
                await timer.WaitForNextTickAsync(token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Expected on deactivation.
        }
        finally
        {
            try
            {
                _provider.ResetBaselines();
            }
            catch (Exception)
            {
                // Best-effort baseline reset; never mask loop exit with an unobserved fault.
            }
        }
    }

    public void Dispose()
    {
        lock (_lifecycleSync)
        {
            if (_disposed != 0)
            {
                return;
            }

            SetActive(false);
            _disposed = 1;
            // Never wait on a native read from the WPF dispatcher.
            _ = _samplingTask.ContinueWith(
                _ =>
                {
                    try
                    {
                        _provider.Dispose();
                    }
                    catch (Exception)
                    {
                        // Best-effort native cleanup on shutdown.
                    }
                },
                TaskScheduler.Default);
        }
    }

    private static double? NormalizePercent(double? value) =>
        value is double v && double.IsFinite(v) ? Math.Clamp(v, 0.0, 100.0) : null;

    private static double? NormalizeRate(double? value) =>
        value is double v && double.IsFinite(v) && v >= 0 ? v : null;

    private static string AppendSeverityCue(string baseText, MonitorSeverity severity) => severity switch
    {
        MonitorSeverity.Warning => $"{baseText} · High",
        MonitorSeverity.Critical => $"{baseText} · Critical",
        _ => baseText,
    };

    private static MonitorSeverity ResolveSeverity(double? percent)
    {
        if (percent is null || double.IsNaN(percent.Value) || double.IsInfinity(percent.Value))
        {
            return MonitorSeverity.Unavailable;
        }

        if (percent >= SystemMonitorOptions.CriticalThresholdPercent)
        {
            return MonitorSeverity.Critical;
        }

        if (percent >= SystemMonitorOptions.WarningThresholdPercent)
        {
            return MonitorSeverity.Warning;
        }

        return MonitorSeverity.Normal;
    }

    private static void DefaultUiDispatch(Action action)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _ = dispatcher.BeginInvoke(action);
        }
    }
}
