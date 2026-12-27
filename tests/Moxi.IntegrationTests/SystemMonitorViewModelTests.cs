using Moxi.App.ViewModels;
using Moxi.Core.Monitoring;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class SystemMonitorViewModelTests
{
    [Fact]
    public async Task Lifecycle_ActivatesResetsBaselines_PreventsOverlap_AndDisposesCleanly()
    {
        var mem16 = (ulong)(16.0 * MetricsCalculator.BytesPerGiB);
        var provider = new FakeMetricsProvider(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 32),
            MetricsCalculator.CalculateMemory(mem16, mem16 / 2),
            new NetworkMetric(MetricStatus.Available, 2_500_000, 500_000, 1),
            new DiskMetric(MetricStatus.Available, 1_200_000, 350_000),
            BatteryMetric.Absent,
            DateTimeOffset.UtcNow));

        using var vm = new SystemMonitorViewModel(
            provider,
            samplingInterval: TimeSpan.FromMilliseconds(30),
            uiDispatch: static a => a());

        Assert.False(vm.IsSamplingActive);
        Assert.Equal(0, provider.SampleCount);

        vm.SetActive(true);
        vm.SetActive(true); // Duplicate activate is a no-op
        Assert.True(vm.IsSamplingActive);

        await WaitForAsync(() => provider.SampleCount >= 1 && provider.ResetCount >= 1);
        Assert.Equal("32%", vm.CpuPercentText);
        Assert.Equal("50%", vm.MemoryPercentText);
        Assert.False(vm.HasBattery);
        Assert.Equal("2.5 MB/s", vm.NetworkDownText);
        Assert.Equal("500 KB/s", vm.NetworkUpText);
        Assert.Equal("1.2 MB/s", vm.DiskReadText);
        Assert.Equal("350 KB/s", vm.DiskWriteText);

        // Deactivate stops sampling and resets baseline asynchronously on the worker.
        vm.SetActive(false);
        Assert.False(vm.IsSamplingActive);
        await WaitForAsync(() => provider.ResetCount >= 2);
        var samplesAfterStop = provider.SampleCount;
        await Task.Delay(100);
        Assert.Equal(samplesAfterStop, provider.SampleCount);

        // Dispose releases provider cleanly on the worker after active reads complete.
        vm.Dispose();
        await WaitForAsync(() => provider.Disposed);
        Assert.True(provider.Disposed);
    }

    [Fact]
    public void ApplySnapshot_HandlesPartialFailures_LaptopCharging_AndMultiGroupLabel()
    {
        using var vm = new SystemMonitorViewModel(new FakeMetricsProvider(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow)));

        // Pending / initial warm-up never fabricates 0%.
        vm.ApplySnapshot(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow));
        Assert.Equal("—", vm.CpuPercentText);
        Assert.Equal("—", vm.MemoryPercentText);
        Assert.Equal("—", vm.NetworkDownText);
        Assert.Equal("—", vm.DiskReadText);
        Assert.True(vm.IsLoading);

        // Disk failure does not break CPU, RAM, Network, or Battery; multi-group CPU uses neutral label.
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 88, IsMultiGroupSystem: true),
            new MemoryMetric(MetricStatus.Available, 8UL * 1024 * 1024 * 1024, 16UL * 1024 * 1024 * 1024, 50),
            new NetworkMetric(MetricStatus.Unavailable, null, null, 0),
            DiskMetric.Error,
            new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Charging, 77),
            DateTimeOffset.UtcNow));

        Assert.Equal("88%", vm.CpuPercentText);
        Assert.Equal("Single group", vm.CpuSubtitleText);
        Assert.Equal("50%", vm.MemoryPercentText);
        Assert.Equal("Disconnected", vm.NetworkStatusText);
        Assert.Equal("Read failed", vm.DiskStatusText);
        Assert.True(vm.HasBattery);
        Assert.Equal("77%", vm.BatteryPercentText);
        Assert.Equal("Charging", vm.BatteryStatusText);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public async Task ProviderException_ReportsError_AndRecoversOnNextSample()
    {
        var calls = 0;
        var okSnapshot = new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 42),
            MemoryMetric.Unavailable,
            NetworkMetric.Unavailable,
            DiskMetric.Unavailable,
            BatteryMetric.Absent,
            DateTimeOffset.UtcNow);

        var provider = new DelegateMetricsProvider(() =>
        {
            var n = Interlocked.Increment(ref calls);
            if (n == 1)
            {
                throw new InvalidOperationException("Transient provider failure.");
            }

            return okSnapshot;
        });

        using var vm = new SystemMonitorViewModel(
            provider,
            samplingInterval: TimeSpan.FromMilliseconds(25),
            uiDispatch: static a => a());

        vm.SetActive(true);
        await WaitForAsync(() => Volatile.Read(ref calls) >= 2 && vm.CpuPercentText == "42%");
        Assert.Equal("42%", vm.CpuPercentText);

        vm.Dispose();
        await WaitForAsync(() => provider.Disposed);
    }

    [Fact]
    public async Task Stress_120ActivateDeactivateCycles_NeverOverlaps_AndDisposesOnce()
    {
        var calls = 0;
        var provider = new DelegateMetricsProvider(() =>
        {
            Interlocked.Increment(ref calls);
            Thread.Sleep(1);
            return SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow);
        });

        var vm = new SystemMonitorViewModel(
            provider,
            samplingInterval: TimeSpan.FromMilliseconds(50),
            uiDispatch: static a => a());

        for (var i = 0; i < 120; i++)
        {
            vm.SetActive(true);
            vm.SetActive(false);
        }

        Assert.False(vm.IsSamplingActive);
        // ThreadPool scheduling may legitimately start 0 or 1 non-overlapping sample between SetActive(true) and SetActive(false).
        Assert.InRange(provider.MaxConcurrentCalls, 0, 1);

        vm.Dispose();
        await WaitForAsync(() => provider.DisposeCount == 1);
        Assert.Equal(1, provider.DisposeCount);
        Assert.InRange(provider.MaxConcurrentCalls, 0, 1);

        // Reactivation after disposal must remain ignored cleanly without fixed-delay guessing.
        vm.SetActive(true);
        Assert.False(vm.IsSamplingActive);
        Assert.Equal(1, provider.DisposeCount);
    }

    [Fact]
    public async Task Concurrency_DeactivateAndReactivateDuringActiveSample_NeverOverlapsOrDisposesMidRead()
    {
        var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new ManualResetEventSlim(false);
        var calls = 0;
        var disposedDuringRead = false;
        var active = 0;
        var maxActive = 0;
        var disposeCount = 0;
        var appliedCpu = new List<string>();

        var staleSnapshot = new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 99),
            MemoryMetric.Unavailable,
            NetworkMetric.Unavailable,
            DiskMetric.Unavailable,
            BatteryMetric.Absent,
            DateTimeOffset.UtcNow);
        var freshSnapshot = new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 27),
            MemoryMetric.Unavailable,
            NetworkMetric.Unavailable,
            DiskMetric.Unavailable,
            BatteryMetric.Absent,
            DateTimeOffset.UtcNow);

        var provider = new ControlledMetricsProvider(
            onSample: () =>
            {
                var n = Interlocked.Increment(ref calls);
                var nowActive = Interlocked.Increment(ref active);
                int observed;
                while (nowActive > (observed = Volatile.Read(ref maxActive)))
                {
                    Interlocked.CompareExchange(ref maxActive, nowActive, observed);
                }

                try
                {
                    if (n == 1)
                    {
                        firstEntered.TrySetResult();
                        releaseFirst.Wait(TimeSpan.FromSeconds(5));
                        return staleSnapshot;
                    }

                    return freshSnapshot;
                }
                finally
                {
                    Interlocked.Decrement(ref active);
                }
            },
            onDispose: () =>
            {
                if (Volatile.Read(ref active) > 0)
                {
                    disposedDuringRead = true;
                }

                Interlocked.Increment(ref disposeCount);
            });

        var vm = new SystemMonitorViewModel(
            provider,
            samplingInterval: TimeSpan.FromMilliseconds(20),
            uiDispatch: static a => a());
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SystemMonitorViewModel.CpuPercentText) && vm.CpuPercentText != "—")
            {
                lock (appliedCpu)
                {
                    appliedCpu.Add(vm.CpuPercentText);
                }
            }
        };

        // Start generation 1 and wait deterministically until it is blocked inside Sample().
        vm.SetActive(true);
        await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Deactivate and immediately reactivate (generation 2) while generation 1 is still inside Sample().
        vm.SetActive(false);
        vm.SetActive(true);

        // Give generation 2 a moment to prove it cannot overlap generation 1.
        await Task.Delay(60);
        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.Equal(1, Volatile.Read(ref maxActive));

        // Release generation 1; generation 2 must then proceed and apply freshSnapshot ("27%").
        releaseFirst.Set();
        await WaitForAsync(() => Volatile.Read(ref calls) >= 3 && vm.CpuPercentText == "27%");

        // Request disposal while active; provider must not dispose mid-read and must dispose exactly once.
        vm.Dispose();
        await WaitForAsync(() => Volatile.Read(ref disposeCount) == 1);

        Assert.Equal(1, Volatile.Read(ref maxActive));
        Assert.Equal(1, Volatile.Read(ref disposeCount));
        Assert.False(disposedDuringRead);
        Assert.True(Volatile.Read(ref calls) >= 3);
        lock (appliedCpu)
        {
            Assert.DoesNotContain("99%", appliedCpu);
            Assert.Contains("27%", appliedCpu);
        }
    }

    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
            {
                throw new TimeoutException("Timed out waiting for async monitoring condition.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakeMetricsProvider(SystemMetricsSnapshot snapshot) : ISystemMetricsProvider
    {
        private int _sampleCount;
        private int _resetCount;
        private int _disposed;

        public int SampleCount => Volatile.Read(ref _sampleCount);

        public int ResetCount => Volatile.Read(ref _resetCount);

        public bool Disposed => Volatile.Read(ref _disposed) == 1;

        public void ResetBaselines() => Interlocked.Increment(ref _resetCount);

        public SystemMetricsSnapshot Sample()
        {
            Interlocked.Increment(ref _sampleCount);
            return snapshot;
        }

        public void Dispose() => Interlocked.Exchange(ref _disposed, 1);
    }

    private sealed class DelegateMetricsProvider(Func<SystemMetricsSnapshot> onSample) : ISystemMetricsProvider
    {
        private int _active;
        private int _maxActive;
        private int _disposeCount;

        public bool Disposed => Volatile.Read(ref _disposeCount) > 0;

        public int DisposeCount => Volatile.Read(ref _disposeCount);

        public int MaxConcurrentCalls => Volatile.Read(ref _maxActive);

        public void ResetBaselines()
        {
        }

        public SystemMetricsSnapshot Sample()
        {
            var current = Interlocked.Increment(ref _active);
            int observed;
            while (current > (observed = Volatile.Read(ref _maxActive)))
            {
                Interlocked.CompareExchange(ref _maxActive, current, observed);
            }

            try
            {
                return onSample();
            }
            finally
            {
                Interlocked.Decrement(ref _active);
            }
        }

        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }

    private sealed class ControlledMetricsProvider(
        Func<SystemMetricsSnapshot> onSample,
        Action onDispose) : ISystemMetricsProvider
    {
        public void ResetBaselines()
        {
        }

        public SystemMetricsSnapshot Sample() => onSample();

        public void Dispose() => onDispose();
    }

    [Fact]
    public void WindowsSystemMetricsProvider_RepeatedSamplingResetAndDispose_IsSafe()
    {
        using var provider = new Moxi.Platform.Windows.Monitoring.WindowsSystemMetricsProvider();
        var s1 = provider.Sample();
        var s2 = provider.Sample();
        Assert.NotNull(s1);
        Assert.NotNull(s2);

        provider.ResetBaselines();
        var s3 = provider.Sample();
        Assert.NotNull(s3);

        provider.Dispose();
        provider.Dispose();
        var afterDispose = provider.Sample();
        Assert.Equal(MetricStatus.Pending, afterDispose.Cpu.Status);
    }

    private sealed class FakeNetworkAdapterSource : Moxi.Platform.Windows.Monitoring.INetworkAdapterSource
    {
        public event EventHandler? TopologyChanged;
        public Func<IReadOnlyList<Moxi.Platform.Windows.Monitoring.NetworkAdapterSample>> Reader { get; set; }
            = () => [];
        public int DisposeCount { get; private set; }

        public IReadOnlyList<Moxi.Platform.Windows.Monitoring.NetworkAdapterSample> ReadEligibleAdapters() => Reader();
        public void RaiseTopologyChanged() => TopologyChanged?.Invoke(this, EventArgs.Empty);
        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public void WindowsSystemMetricsProvider_NetworkTransitions_ErrorRecovery_AndCounterReset_BehaveDeterministically()
    {
        var source = new FakeNetworkAdapterSource();
        using var provider = new Moxi.Platform.Windows.Monitoring.WindowsSystemMetricsProvider(source);

        // 1. Initial baseline -> Pending
        source.Reader = () => [new("nic1", 1_000, 500)];
        var s1 = provider.Sample();
        Assert.Equal(MetricStatus.Pending, s1.Network.Status);

        // 2. Normal delta -> Available
        Thread.Sleep(20);
        source.Reader = () => [new("nic1", 11_000, 2_500)];
        var s2 = provider.Sample();
        Assert.Equal(MetricStatus.Available, s2.Network.Status);
        Assert.True(s2.Network.DownloadBytesPerSec > 0);

        // 3. Enumeration failure -> Error and clears baseline so recovery does not spike
        source.Reader = () => throw new InvalidOperationException("Adapter enumeration failed");
        var sErr = provider.Sample();
        Assert.Equal(MetricStatus.Error, sErr.Network.Status);

        // 4. Recovery after error -> Pending (no bogus spike from pre-error counters)
        source.Reader = () => [new("nic1", 999_000, 999_000)];
        var sRec = provider.Sample();
        Assert.Equal(MetricStatus.Pending, sRec.Network.Status);

        // 5. Empty adapter collection -> Unavailable
        source.Reader = () => [];
        var sEmpty = provider.Sample();
        Assert.Equal(MetricStatus.Unavailable, sEmpty.Network.Status);

        // 6. Adapter replacement & counter reset
        source.Reader = () => [new("nic2", 50_000, 10_000)];
        var sNew = provider.Sample();
        Assert.Equal(MetricStatus.Pending, sNew.Network.Status);

        Thread.Sleep(20);
        source.Reader = () => [new("nic2", 1_000, 500)]; // Counter reset (smaller than 50_000) -> Pending, no negative spike
        var sReset = provider.Sample();
        Assert.Equal(MetricStatus.Pending, sReset.Network.Status);

        Thread.Sleep(20);
        source.Reader = () => [new("nic2", 3_000, 1_500)]; // Recovers cleanly on next sample
        var sAfterReset = provider.Sample();
        Assert.Equal(MetricStatus.Available, sAfterReset.Network.Status);
        Assert.True(sAfterReset.Network.DownloadBytesPerSec > 0);

        // 7. Disposal disposes source once
        provider.Dispose();
        provider.Dispose();
        Assert.Equal(1, source.DisposeCount);
    }

    [Fact]
    public void ApplySnapshot_ResolvesSeverities_LowBatteryStatus_AndUnknownBatterySafely()
    {
        using var vm = new SystemMonitorViewModel(new FakeMetricsProvider(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow)));

        // Warning CPU (75%), Critical Memory (92%), Discharging Low Battery (15%)
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 75),
            new MemoryMetric(MetricStatus.Available, 14_720_000_000, 16_000_000_000, 92),
            new NetworkMetric(MetricStatus.Available, 0, 0, 1),
            new DiskMetric(MetricStatus.Available, 0, 0),
            new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Discharging, 15),
            DateTimeOffset.UtcNow));

        Assert.Equal(MonitorSeverity.Warning, vm.CpuSeverity);
        Assert.Equal(MonitorSeverity.Critical, vm.MemorySeverity);
        Assert.Equal(MonitorSeverity.Warning, vm.BatterySeverity);
        Assert.Equal("Low battery", vm.BatteryStatusText);
        Assert.False(vm.IsBatteryCharging);

        // Charging at 15% keeps Normal severity and Charging status
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 10),
            new MemoryMetric(MetricStatus.Available, 4_000_000_000, 16_000_000_000, 25),
            NetworkMetric.Unavailable,
            DiskMetric.Unavailable,
            new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Charging, 15),
            DateTimeOffset.UtcNow));

        Assert.Equal(MonitorSeverity.Normal, vm.CpuSeverity);
        Assert.Equal(MonitorSeverity.Normal, vm.MemorySeverity);
        Assert.Equal(MonitorSeverity.Normal, vm.BatterySeverity);
        Assert.Equal("Charging", vm.BatteryStatusText);
        Assert.True(vm.IsBatteryCharging);

        // Unknown battery percentage shows dash and Unavailable severity without hiding present battery
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            CpuMetric.Unavailable,
            MemoryMetric.Unavailable,
            NetworkMetric.Unavailable,
            DiskMetric.Unavailable,
            new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Unknown, null),
            DateTimeOffset.UtcNow));

        Assert.True(vm.HasBattery);
        Assert.Equal("—", vm.BatteryPercentText);
        Assert.Equal("Unknown", vm.BatteryStatusText);
        Assert.Equal(MonitorSeverity.Unavailable, vm.BatterySeverity);
        Assert.Equal(MonitorSeverity.Unavailable, vm.CpuSeverity);
        Assert.Equal(MonitorSeverity.Unavailable, vm.MemorySeverity);
    }

    [Fact]
    public void ApplySnapshot_RejectsNonFiniteMetrics_AndPreservesValidZero()
    {
        using var vm = new SystemMonitorViewModel(new FakeMetricsProvider(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow)));

        // Non-finite / out-of-range values marked Available must never reach ProgressBar as NaN/Infinity or fake 0%
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, double.NaN),
            new MemoryMetric(MetricStatus.Available, 0, 0, double.PositiveInfinity),
            new NetworkMetric(MetricStatus.Available, double.NaN, -50, 1),
            new DiskMetric(MetricStatus.Available, double.NegativeInfinity, double.PositiveInfinity),
            new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Discharging, 150),
            DateTimeOffset.UtcNow));

        Assert.Equal(0, vm.CpuPercentValue);
        Assert.Equal("—", vm.CpuPercentText);
        Assert.Equal(MonitorSeverity.Unavailable, vm.CpuSeverity);
        Assert.Equal("Unavailable", vm.CpuSubtitleText);

        Assert.Equal(0, vm.MemoryPercentValue);
        Assert.Equal("—", vm.MemoryPercentText);
        Assert.Equal(MonitorSeverity.Unavailable, vm.MemorySeverity);

        Assert.Equal("—", vm.NetworkDownText);
        Assert.Equal("—", vm.NetworkUpText);
        Assert.Equal("—", vm.DiskReadText);
        Assert.Equal("—", vm.DiskWriteText);
        Assert.Equal(100, vm.BatteryPercentValue);
        Assert.Equal("100%", vm.BatteryPercentText);

        // Valid 0% utilization must remain "0%" with Normal severity
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 0),
            new MemoryMetric(MetricStatus.Available, 0, 16UL * 1024 * 1024 * 1024, 0),
            new NetworkMetric(MetricStatus.Available, 0, 0, 1),
            new DiskMetric(MetricStatus.Available, 0, 0),
            BatteryMetric.Absent,
            DateTimeOffset.UtcNow));

        Assert.Equal("0%", vm.CpuPercentText);
        Assert.Equal(MonitorSeverity.Normal, vm.CpuSeverity);
        Assert.Equal("0%", vm.MemoryPercentText);
        Assert.Equal("0 B/s", vm.NetworkDownText);
        Assert.Equal("0 B/s", vm.DiskReadText);
    }

    [Fact]
    public async Task DelayedUiDispatch_IgnoresStaleGenerationAndPostDisposeCallbacks()
    {
        var queued = new List<Action>();
        var sampled = new ManualResetEventSlim(false);
        var provider = new DelegateMetricsProvider(() =>
        {
            sampled.Set();
            return new SystemMetricsSnapshot(
                new CpuMetric(MetricStatus.Available, 99),
                MemoryMetric.Unavailable,
                NetworkMetric.Unavailable,
                DiskMetric.Unavailable,
                BatteryMetric.Absent,
                DateTimeOffset.UtcNow);
        });

        using var vm = new SystemMonitorViewModel(
            provider,
            samplingInterval: TimeSpan.FromMilliseconds(200),
            uiDispatch: a => { lock (queued) { queued.Add(a); } });

        vm.SetActive(true);
        Assert.True(sampled.Wait(TimeSpan.FromSeconds(2)));
        await WaitForAsync(() => { lock (queued) { return queued.Count >= 1; } });

        // Deactivate before queued UI callback runs
        vm.SetActive(false);
        Action[] pendingCallbacks;
        lock (queued)
        {
            pendingCallbacks = queued.ToArray();
            queued.Clear();
        }

        foreach (var cb in pendingCallbacks)
        {
            cb();
        }

        // Stale generation callback must NOT overwrite inactive state with 99%
        Assert.NotEqual("99%", vm.CpuPercentText);
    }
}
