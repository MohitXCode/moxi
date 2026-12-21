namespace Moxi.Core.Monitoring;

/// <summary>
/// Provides point-in-time system resource readings. Implementations isolate native OS APIs
/// and must never require administrator elevation or collect personal/network identifiers.
/// </summary>
public interface ISystemMetricsProvider : IDisposable
{
    /// <summary>
    /// Clears previous counter deltas so the next <see cref="Sample"/> establishes a clean baseline
    /// after pause, collapse, display power-off, or system resume.
    /// </summary>
    void ResetBaselines();

    /// <summary>
    /// Collects a single non-blocking snapshot of system resource metrics.
    /// </summary>
    SystemMetricsSnapshot Sample();
}
