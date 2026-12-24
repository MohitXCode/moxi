using System.Diagnostics;

namespace Moxi.Core.Motion;

/// <summary>
/// Provides monotonic elapsed-time timestamps independent of wall-clock adjustments.
/// </summary>
public interface IMonotonicClock
{
    /// <summary>
    /// Returns a monotonic timestamp in seconds.
    /// </summary>
    double GetTimestampSeconds();
}

/// <summary>
/// Production monotonic clock backed by <see cref="Stopwatch"/>.
/// </summary>
public sealed class StopwatchMonotonicClock : IMonotonicClock
{
    public static StopwatchMonotonicClock Instance { get; } = new();

    private static readonly double InvFrequency = 1.0 / Stopwatch.Frequency;

    public double GetTimestampSeconds() => Stopwatch.GetTimestamp() * InvFrequency;
}
