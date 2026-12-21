using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Moxi.Core.Monitoring;

namespace Moxi.App.ViewModels;

/// <summary>
/// View model for the lightweight System Monitor widget.
/// Sampling runs strictly while active (selected, expanded, visible, display on, system awake)
/// on a single non-overlapping background loop, stopping and resetting baselines immediately on exit.
/// </summary>
public sealed partial class SystemMonitorViewModel : ObservableObject, IDisposable
{
    private static readonly SolidColorBrush CpuNormalBrush = CreateFrozenBrush(0x8B, 0x9C, 0xFF);
    private static readonly SolidColorBrush MemoryNormalBrush = CreateFrozenBrush(0x66, 0xD9, 0xB3);
    private static readonly SolidColorBrush BatteryNormalBrush = CreateFrozenBrush(0x8B, 0x9C, 0xFF);
    private static readonly SolidColorBrush WarningBrush = CreateFrozenBrush(0xEA, 0xB9, 0x6A);
    private static readonly SolidColorBrush CriticalBrush = CreateFrozenBrush(0xF0, 0x80, 0x80);

    private readonly ISystemMetricsProvider _provider;
    private readonly TimeSpan _samplingInterval;
    private readonly Action<Action> _uiDispatch;
    private readonly object _lifecycleSync = new();

    private CancellationTokenSource? _samplingCts;
    private Task? _samplingTask;
    private long _generation;
    private int _isActive;
    private int _sampleInFlight;
    private int _disposed;

    [ObservableProperty]
    private string _cpuPercentText = "—";

    [ObservableProperty]
    private double _cpuPercentValue;

    [ObservableProperty]
    private string _cpuSubtitleText = "System total";

    [ObservableProperty]
    private Brush _cpuAccentBrush = CpuNormalBrush;

    [ObservableProperty]
    private string _memoryPercentText = "—";

    [ObservableProperty]
    private double _memoryPercentValue;

    [ObservableProperty]
    private string _memoryDetailText = "Physical RAM";

    [ObservableProperty]
    private Brush _memoryAccentBrush = MemoryNormalBrush;

    [ObservableProperty]
    private bool _hasBattery;

    [ObservableProperty]
    private string _batteryPercentText = "—";

    [ObservableProperty]
    private double _batteryPercentValue;

    [ObservableProperty]
    private string _batteryStatusText = string.Empty;

    [ObservableProperty]
    private Brush _batteryAccentBrush = BatteryNormalBrush;

    [ObservableProperty]
    private string _networkDownText = "—";

    [ObservableProperty]
    private string _networkUpText = "—";

    [ObservableProperty]
    private string _networkStatusText = "Throughput";

    [ObservableProperty]
    private string _diskReadText = "—";

    [ObservableProperty]
    private string _diskWriteText = "—";

    [ObservableProperty]
    private string _diskStatusText = "Activity";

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
            if (active && Volatile.Read(ref _isActive) == 1)
            {
                return;
            }

            if (!active && Volatile.Read(ref _isActive) == 0)
            {
                return;
            }

            if (active)
            {
                Volatile.Write(ref _isActive, 1);
                var gen = Interlocked.Increment(ref _generation);
                _provider.ResetBaselines();
                IsLoading = true;

                var cts = new CancellationTokenSource();
                _samplingCts = cts;
                _samplingTask = RunSamplingLoopAsync(gen, cts.Token);
            }
            else
            {
                StopSamplingLocked();
                _provider.ResetBaselines();
            }
        }
    }

    /// <summary>
    /// Applies a snapshot directly (used by deterministic tests and DEBUG preview scenarios).
    /// </summary>
    public void ApplySnapshot(SystemMetricsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        // CPU
        CpuPercentText = snapshot.Cpu.Status == MetricStatus.Available
            ? MetricsCalculator.FormatPercent(snapshot.Cpu.UsagePercent)
            : "—";
        CpuPercentValue = snapshot.Cpu.Status == MetricStatus.Available
            ? Math.Clamp(snapshot.Cpu.UsagePercent ?? 0, 0, 100)
            : 0;
        CpuSubtitleText = snapshot.Cpu.Status switch
        {
            MetricStatus.Pending => "Sampling…",
            MetricStatus.Unavailable => "Unavailable",
            MetricStatus.Error => "Read failed",
            _ => snapshot.Cpu.IsMultiGroupSystem ? "Group 0 only" : "System total",
        };
        CpuAccentBrush = ResolveUsageBrush(snapshot.Cpu.UsagePercent, CpuNormalBrush);

        // Physical Memory
        MemoryPercentText = snapshot.Memory.Status == MetricStatus.Available
            ? MetricsCalculator.FormatPercent(snapshot.Memory.UsagePercent)
            : "—";
        MemoryPercentValue = snapshot.Memory.Status == MetricStatus.Available
            ? Math.Clamp(snapshot.Memory.UsagePercent ?? 0, 0, 100)
            : 0;
        MemoryDetailText = snapshot.Memory.Status switch
        {
            MetricStatus.Available => MetricsCalculator.FormatMemoryGiB(snapshot.Memory.UsedBytes, snapshot.Memory.TotalBytes),
            MetricStatus.Pending => "Sampling…",
            MetricStatus.Unavailable => "Unavailable",
            _ => "Read failed",
        };
        MemoryAccentBrush = ResolveUsageBrush(snapshot.Memory.UsagePercent, MemoryNormalBrush);

        // Battery (hidden on desktops without a system battery)
        HasBattery = snapshot.Battery.IsPresent;
        if (snapshot.Battery.IsPresent)
        {
            BatteryPercentText = snapshot.Battery.Percent is int pct ? $"{pct}%" : "—";
            BatteryPercentValue = snapshot.Battery.Percent ?? 0;
            BatteryStatusText = snapshot.Battery.ChargeState switch
            {
                BatteryChargeState.Charging => "Charging",
                BatteryChargeState.PluggedIn => "Plugged in",
                BatteryChargeState.Discharging => "On battery",
                _ => "Unknown",
            };
            BatteryAccentBrush = snapshot.Battery.Percent is <= SystemMonitorOptions.LowBatteryThresholdPercent
                && snapshot.Battery.ChargeState != BatteryChargeState.Charging
                ? WarningBrush
                : BatteryNormalBrush;
        }
        else
        {
            BatteryPercentText = "—";
            BatteryPercentValue = 0;
            BatteryStatusText = string.Empty;
        }

        // Network throughput
        NetworkDownText = snapshot.Network.Status == MetricStatus.Available
            ? MetricsCalculator.FormatRate(snapshot.Network.DownloadBytesPerSec)
            : "—";
        NetworkUpText = snapshot.Network.Status == MetricStatus.Available
            ? MetricsCalculator.FormatRate(snapshot.Network.UploadBytesPerSec)
            : "—";
        NetworkStatusText = snapshot.Network.Status switch
        {
            MetricStatus.Pending => "Baseline…",
            MetricStatus.Unavailable => "Disconnected",
            MetricStatus.Error => "Unavailable",
            _ => "Throughput",
        };

        // Disk activity
        DiskReadText = snapshot.Disk.Status == MetricStatus.Available
            ? MetricsCalculator.FormatRate(snapshot.Disk.ReadBytesPerSec)
            : "—";
        DiskWriteText = snapshot.Disk.Status == MetricStatus.Available
            ? MetricsCalculator.FormatRate(snapshot.Disk.WriteBytesPerSec)
            : "—";
        DiskStatusText = snapshot.Disk.Status switch
        {
            MetricStatus.Pending => "Baseline…",
            MetricStatus.Unavailable => "Unavailable",
            MetricStatus.Error => "Read failed",
            _ => "Activity",
        };

        IsLoading = snapshot.Cpu.Status == MetricStatus.Pending
            && snapshot.Memory.Status == MetricStatus.Pending;
    }

    private async Task RunSamplingLoopAsync(long generation, CancellationToken token)
    {
        try
        {
            // Collect baseline immediately, then wait a brief interval for the first delta.
            await SampleOnceAsync(generation, token).ConfigureAwait(false);
            using var timer = new PeriodicTimer(_samplingInterval);
            while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
            {
                await SampleOnceAsync(generation, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected on deactivation/shutdown.
        }
    }

    private async Task SampleOnceAsync(long generation, CancellationToken token)
    {
        if (token.IsCancellationRequested || Interlocked.CompareExchange(ref _sampleInFlight, 1, 0) != 0)
        {
            return;
        }

        try
        {
            var snapshot = await Task.Run(_provider.Sample, token).ConfigureAwait(false);
            if (token.IsCancellationRequested || Volatile.Read(ref _generation) != generation)
            {
                return;
            }

            _uiDispatch(() =>
            {
                if (Volatile.Read(ref _disposed) == 0
                    && Volatile.Read(ref _isActive) == 1
                    && Volatile.Read(ref _generation) == generation)
                {
                    ApplySnapshot(snapshot);
                }
            });
        }
        catch (OperationCanceledException)
        {
            // Expected on cancellation.
        }
        finally
        {
            Interlocked.Exchange(ref _sampleInFlight, 0);
        }
    }

    private void StopSamplingLocked()
    {
        Volatile.Write(ref _isActive, 0);
        Interlocked.Increment(ref _generation);

        var cts = _samplingCts;
        _samplingCts = null;
        _samplingTask = null;

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        Task? activeTask;
        lock (_lifecycleSync)
        {
            activeTask = _samplingTask;
            StopSamplingLocked();
        }

        if (activeTask is not null)
        {
            try
            {
                activeTask.Wait(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // Best-effort bounded wait before releasing native PDH handles.
            }
        }

        _provider.Dispose();
    }

    private static Brush ResolveUsageBrush(double? percent, Brush normal)
    {
        if (percent is null)
        {
            return normal;
        }

        if (percent >= SystemMonitorOptions.CriticalThresholdPercent)
        {
            return CriticalBrush;
        }

        if (percent >= SystemMonitorOptions.WarningThresholdPercent)
        {
            return WarningBrush;
        }

        return normal;
    }

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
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
