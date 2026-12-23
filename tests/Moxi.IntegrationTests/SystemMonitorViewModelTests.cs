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

        var callsAfterDispose = Volatile.Read(ref calls);
        await Task.Delay(80);
        Assert.Equal(callsAfterDispose, Volatile.Read(ref calls));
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
}
