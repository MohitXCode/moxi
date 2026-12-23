using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Moxi.Core.Monitoring;

namespace Moxi.Platform.Windows.Monitoring;

internal readonly record struct NetworkAdapterSample(
    string Id,
    long BytesReceived,
    long BytesSent);

internal interface INetworkAdapterSource : IDisposable
{
    event EventHandler? TopologyChanged;
    IReadOnlyList<NetworkAdapterSample> ReadEligibleAdapters();
}

internal sealed class SystemNetworkAdapterSource : INetworkAdapterSource
{
    private NetworkInterface[]? _cachedUpInterfaces;
    private int _dirty = 1;
    private bool _disposed;

    public event EventHandler? TopologyChanged;

    public SystemNetworkAdapterSource()
    {
        NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
    }

    private void OnNetworkChanged(object? sender, EventArgs e)
    {
        Volatile.Write(ref _dirty, 1);
        TopologyChanged?.Invoke(this, EventArgs.Empty);
    }

    public IReadOnlyList<NetworkAdapterSample> ReadEligibleAdapters()
    {
        var interfaces = GetEligibleNetworkInterfaces();
        var samples = new List<NetworkAdapterSample>(interfaces.Length);
        for (var i = 0; i < interfaces.Length; i++)
        {
            var nic = interfaces[i];
            IPInterfaceStatistics stats;
            try
            {
                stats = nic.GetIPStatistics();
            }
            catch
            {
                Volatile.Write(ref _dirty, 1);
                continue;
            }

            if (stats.BytesReceived < 0 || stats.BytesSent < 0)
            {
                continue;
            }

            samples.Add(new NetworkAdapterSample(nic.Id, stats.BytesReceived, stats.BytesSent));
        }

        return samples;
    }

    private NetworkInterface[] GetEligibleNetworkInterfaces()
    {
        if (_cachedUpInterfaces is not null && Interlocked.Exchange(ref _dirty, 0) == 0)
        {
            return _cachedUpInterfaces;
        }

        Volatile.Write(ref _dirty, 0);
        var all = NetworkInterface.GetAllNetworkInterfaces();
        var eligible = new List<NetworkInterface>(all.Length);
        for (var i = 0; i < all.Length; i++)
        {
            var nic = all[i];
            if (nic.OperationalStatus != OperationalStatus.Up)
            {
                continue;
            }

            if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp)
            {
                continue;
            }

            eligible.Add(nic);
        }

        _cachedUpInterfaces = eligible.ToArray();
        return _cachedUpInterfaces;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
        _cachedUpInterfaces = null;
    }
}

/// <summary>
/// Native Windows implementation of <see cref="ISystemMetricsProvider"/> using zero-admin APIs:
/// <c>GetSystemTimes</c>, <c>GlobalMemoryStatusEx</c>, <c>GetSystemPowerStatus</c>,
/// <c>NetworkInterface</c> byte counters, and PDH English physical-disk counters.
/// </summary>
public sealed class WindowsSystemMetricsProvider : ISystemMetricsProvider
{
    private const uint PdhFmtDouble = 0x00000200;
    private const uint PdhCstatusValidData = 0x00000000;
    private const uint PdhCstatusNewData = 0x00000001;

    private readonly object _sync = new();
    private readonly bool _isMultiGroupSystem;
    private readonly INetworkAdapterSource _networkSource;

    private bool _hasCpuBaseline;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    private long _prevNetTimestamp;
    private Dictionary<string, (ulong Received, ulong Sent)> _prevNetCounters = new(StringComparer.Ordinal);
    private Dictionary<string, (ulong Received, ulong Sent)> _nextNetCounters = new(StringComparer.Ordinal);

    private IntPtr _pdhQuery;
    private IntPtr _pdhReadCounter;
    private IntPtr _pdhWriteCounter;
    private bool _pdhHasBaseline;
    private bool _pdhUnavailable;
    private bool _disposed;

    public WindowsSystemMetricsProvider()
        : this(new SystemNetworkAdapterSource())
    {
    }

    internal WindowsSystemMetricsProvider(INetworkAdapterSource networkSource)
    {
        _networkSource = networkSource ?? throw new ArgumentNullException(nameof(networkSource));
        try
        {
            _isMultiGroupSystem = GetActiveProcessorGroupCount() > 1;
        }
        catch
        {
            _isMultiGroupSystem = false;
        }
    }

    public void ResetBaselines()
    {
        lock (_sync)
        {
            _hasCpuBaseline = false;
            _prevIdle = 0;
            _prevKernel = 0;
            _prevUser = 0;

            _prevNetTimestamp = 0;
            _prevNetCounters.Clear();
            _nextNetCounters.Clear();

            ClosePdhQueryLocked();
            _pdhUnavailable = false;
        }
    }

    public SystemMetricsSnapshot Sample()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return SystemMetricsSnapshot.CreatePending(DateTimeOffset.UtcNow);
            }

            var now = DateTimeOffset.UtcNow;
            var cpu = ReadCpuLocked();
            var memory = ReadMemory();
            var network = ReadNetworkLocked();
            var disk = ReadDiskLocked();
            var battery = ReadBattery();

            return new SystemMetricsSnapshot(cpu, memory, network, disk, battery, now);
        }
    }

    private CpuMetric ReadCpuLocked()
    {
        try
        {
            if (!GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
            {
                return CpuMetric.Unavailable;
            }

            var idle = ToUInt64(idleFt);
            var kernel = ToUInt64(kernelFt);
            var user = ToUInt64(userFt);

            if (!_hasCpuBaseline)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasCpuBaseline = true;
                return new CpuMetric(MetricStatus.Pending, null, _isMultiGroupSystem);
            }

            var percent = MetricsCalculator.CalculateCpuPercent(_prevIdle, _prevKernel, _prevUser, idle, kernel, user);
            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;

            return percent is null
                ? new CpuMetric(MetricStatus.Pending, null, _isMultiGroupSystem)
                : new CpuMetric(MetricStatus.Available, percent, _isMultiGroupSystem);
        }
        catch
        {
            return CpuMetric.Error;
        }
    }

    private static MemoryMetric ReadMemory()
    {
        try
        {
            var status = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (!GlobalMemoryStatusEx(ref status))
            {
                return MemoryMetric.Unavailable;
            }

            return MetricsCalculator.CalculateMemory(status.TotalPhys, status.AvailPhys);
        }
        catch
        {
            return MemoryMetric.Error;
        }
    }

    private NetworkMetric ReadNetworkLocked()
    {
        try
        {
            var timestamp = Stopwatch.GetTimestamp();
            var adapters = _networkSource.ReadEligibleAdapters();
            var current = _nextNetCounters;
            current.Clear();
            var elapsed = _prevNetTimestamp > 0
                ? Stopwatch.GetElapsedTime(_prevNetTimestamp, timestamp)
                : TimeSpan.Zero;

            for (var i = 0; i < adapters.Count; i++)
            {
                var nic = adapters[i];
                if (nic.BytesReceived < 0 || nic.BytesSent < 0)
                {
                    continue;
                }

                current[nic.Id] = ((ulong)nic.BytesReceived, (ulong)nic.BytesSent);
            }

            var metric = MetricsCalculator.AggregateNetwork(_prevNetCounters, current, elapsed);
            _prevNetTimestamp = timestamp;
            (_prevNetCounters, _nextNetCounters) = (current, _prevNetCounters);
            return metric;
        }
        catch
        {
            _prevNetTimestamp = 0;
            _prevNetCounters.Clear();
            return NetworkMetric.Error;
        }
    }

    private DiskMetric ReadDiskLocked()
    {
        if (_pdhUnavailable)
        {
            return DiskMetric.Unavailable;
        }

        try
        {
            if (_pdhQuery == IntPtr.Zero)
            {
                if (PdhOpenQueryW(null, IntPtr.Zero, out var query) != 0)
                {
                    _pdhUnavailable = true;
                    return DiskMetric.Unavailable;
                }

                _pdhQuery = query;
                var readStatus = PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Read Bytes/sec", IntPtr.Zero, out var readCounter);
                var writeStatus = PdhAddEnglishCounterW(query, @"\PhysicalDisk(_Total)\Disk Write Bytes/sec", IntPtr.Zero, out var writeCounter);

                if (readStatus != 0 || writeStatus != 0)
                {
                    ClosePdhQueryLocked();
                    _pdhUnavailable = true;
                    return DiskMetric.Unavailable;
                }

                _pdhReadCounter = readCounter;
                _pdhWriteCounter = writeCounter;
                _pdhHasBaseline = false;
            }

            if (PdhCollectQueryData(_pdhQuery) != 0)
            {
                _pdhHasBaseline = false;
                return DiskMetric.Error;
            }

            if (!MetricsCalculator.AdvanceDiskBaseline(ref _pdhHasBaseline))
            {
                return DiskMetric.Pending;
            }

            var readOk = TryGetPdhDouble(_pdhReadCounter, out var readBytesPerSec);
            var writeOk = TryGetPdhDouble(_pdhWriteCounter, out var writeBytesPerSec);

            if (!readOk && !writeOk)
            {
                return DiskMetric.Unavailable;
            }

            return new DiskMetric(
                MetricStatus.Available,
                readOk ? Math.Max(0, readBytesPerSec) : null,
                writeOk ? Math.Max(0, writeBytesPerSec) : null);
        }
        catch
        {
            ClosePdhQueryLocked();
            _pdhUnavailable = true;
            return DiskMetric.Error;
        }
    }

    private static bool TryGetPdhDouble(IntPtr counter, out double value)
    {
        value = 0;
        var status = PdhGetFormattedCounterValue(counter, PdhFmtDouble, out _, out var formatted);
        if (status != 0 || (formatted.CStatus != PdhCstatusValidData && formatted.CStatus != PdhCstatusNewData))
        {
            return false;
        }

        if (double.IsNaN(formatted.DoubleValue) || double.IsInfinity(formatted.DoubleValue))
        {
            return false;
        }

        value = formatted.DoubleValue;
        return true;
    }

    private static BatteryMetric ReadBattery()
    {
        try
        {
            if (!GetSystemPowerStatus(out var status))
            {
                return BatteryMetric.Error;
            }

            return MetricsCalculator.InterpretPowerStatus(status.ACLineStatus, status.BatteryFlag, status.BatteryLifePercent);
        }
        catch
        {
            return BatteryMetric.Error;
        }
    }

    private void ClosePdhQueryLocked()
    {
        if (_pdhQuery != IntPtr.Zero)
        {
            _ = PdhCloseQuery(_pdhQuery);
            _pdhQuery = IntPtr.Zero;
            _pdhReadCounter = IntPtr.Zero;
            _pdhWriteCounter = IntPtr.Zero;
            _pdhHasBaseline = false;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _networkSource.Dispose();
            ClosePdhQueryLocked();
            _prevNetCounters.Clear();
            _nextNetCounters.Clear();
        }
    }

    private static ulong ToUInt64(FileTime ft) => ((ulong)ft.HighDateTime << 32) | ft.LowDateTime;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PdhFmtCounterValueDouble
    {
        public uint CStatus;
        public int Padding;
        public double DoubleValue;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus powerStatus);

    [DllImport("kernel32.dll")]
    private static extern ushort GetActiveProcessorGroupCount();

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(
        IntPtr hCounter,
        uint dwFormat,
        out uint lpdwType,
        out PdhFmtCounterValueDouble pValue);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr hQuery);
}
