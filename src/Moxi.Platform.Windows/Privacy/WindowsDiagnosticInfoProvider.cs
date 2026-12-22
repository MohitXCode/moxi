using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Moxi.Platform.Windows.Privacy;

/// <summary>
/// Collects strictly allowlisted, non-sensitive Windows environment and process metrics
/// for user-initiated diagnostic reports. Never reads usernames, machine names, paths,
/// environment variables, registry values, or window titles.
/// </summary>
public interface IDiagnosticEnvironmentProvider
{
    string AppVersion { get; }

    string BuildConfiguration { get; }

    string WindowsVersion { get; }

    string OsArchitecture { get; }

    string ProcessArchitecture { get; }

    string DotNetVersion { get; }

    (double WorkingSetMb, double PrivateMemoryMb, int HandleCount, int ThreadCount) GetProcessMetrics();
}

public sealed class WindowsDiagnosticInfoProvider : IDiagnosticEnvironmentProvider
{
    public string AppVersion =>
        Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.1.0";

    public string BuildConfiguration =>
#if DEBUG
        "Debug";
#else
        "Release";
#endif

    public string WindowsVersion => Environment.OSVersion.VersionString;

    public string OsArchitecture => RuntimeInformation.OSArchitecture.ToString();

    public string ProcessArchitecture => RuntimeInformation.ProcessArchitecture.ToString();

    public string DotNetVersion => Environment.Version.ToString();

    public (double WorkingSetMb, double PrivateMemoryMb, int HandleCount, int ThreadCount) GetProcessMetrics()
    {
        using var proc = Process.GetCurrentProcess();
        proc.Refresh();
        return (
            proc.WorkingSet64 / (1024.0 * 1024.0),
            proc.PrivateMemorySize64 / (1024.0 * 1024.0),
            proc.HandleCount,
            proc.Threads.Count);
    }
}
