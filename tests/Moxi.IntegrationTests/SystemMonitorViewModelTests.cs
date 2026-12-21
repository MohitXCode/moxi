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
        Assert.Equal(1, provider.ResetCount);

        await Task.Delay(120);
        Assert.True(provider.SampleCount >= 1);
        Assert.Equal("32%", vm.CpuPercentText);
        Assert.Equal("50%", vm.MemoryPercentText);
        Assert.False(vm.HasBattery);
        Assert.Equal("2.5 MB/s", vm.NetworkDownText);
        Assert.Equal("500 KB/s", vm.NetworkUpText);
        Assert.Equal("1.2 MB/s", vm.DiskReadText);
        Assert.Equal("350 KB/s", vm.DiskWriteText);

        // Deactivate stops sampling and resets baseline immediately.
        vm.SetActive(false);
        Assert.False(vm.IsSamplingActive);
        var samplesAfterStop = provider.SampleCount;
        await Task.Delay(100);
        Assert.Equal(samplesAfterStop, provider.SampleCount);
        Assert.Equal(2, provider.ResetCount);

        // Dispose releases provider cleanly.
        vm.Dispose();
        Assert.True(provider.Disposed);
    }

    [Fact]
    public void ApplySnapshot_HandlesPartialFailures_LaptopCharging_AndUnknownStates()
    {
        using var vm = new SystemMonitorViewModel(new FakeMetricsProvider(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow)));

        // Pending / initial warm-up never fabricates 0%.
        vm.ApplySnapshot(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow));
        Assert.Equal("—", vm.CpuPercentText);
        Assert.Equal("—", vm.MemoryPercentText);
        Assert.Equal("—", vm.NetworkDownText);
        Assert.Equal("—", vm.DiskReadText);
        Assert.True(vm.IsLoading);

        // Disk failure does not break CPU, RAM, Network, or Battery.
        vm.ApplySnapshot(new SystemMetricsSnapshot(
            new CpuMetric(MetricStatus.Available, 88),
            new MemoryMetric(MetricStatus.Available, 8UL * 1024 * 1024 * 1024, 16UL * 1024 * 1024 * 1024, 50),
            new NetworkMetric(MetricStatus.Unavailable, null, null, 0),
            DiskMetric.Error,
            new BatteryMetric(MetricStatus.Available, true, BatteryChargeState.Charging, 77),
            DateTimeOffset.UtcNow));

        Assert.Equal("88%", vm.CpuPercentText);
        Assert.Equal("50%", vm.MemoryPercentText);
        Assert.Equal("Disconnected", vm.NetworkStatusText);
        Assert.Equal("Read failed", vm.DiskStatusText);
        Assert.True(vm.HasBattery);
        Assert.Equal("77%", vm.BatteryPercentText);
        Assert.Equal("Charging", vm.BatteryStatusText);
        Assert.False(vm.IsLoading);
    }

    [Fact]
    public void RepeatedActivateDeactivateCycles_DoNotLeakState()
    {
        var provider = new FakeMetricsProvider(SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow));
        using var vm = new SystemMonitorViewModel(
            provider,
            samplingInterval: TimeSpan.FromMilliseconds(500),
            uiDispatch: static a => a());

        for (var i = 0; i < 20; i++)
        {
            vm.SetActive(true);
            vm.SetActive(false);
        }

        Assert.False(vm.IsSamplingActive);
        Assert.Equal(40, provider.ResetCount);
    }

    private sealed class FakeMetricsProvider(SystemMetricsSnapshot snapshot) : ISystemMetricsProvider
    {
        public int SampleCount { get; private set; }

        public int ResetCount { get; private set; }

        public bool Disposed { get; private set; }

        public void ResetBaselines() => ResetCount++;

        public SystemMetricsSnapshot Sample()
        {
            SampleCount++;
            return snapshot;
        }

        public void Dispose() => Disposed = true;
    }
}
