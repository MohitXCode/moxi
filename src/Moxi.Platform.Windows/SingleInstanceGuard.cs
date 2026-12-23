namespace Moxi.Platform.Windows;

/// <summary>
/// Prevents duplicate Moxi instances from running simultaneously in the same user session.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private const string MutexName = @"Local\Moxi.DesktopNotch.SingleInstance";

    private readonly Mutex _mutex;
    private readonly bool _ownsMutex;
    private bool _disposed;

    public SingleInstanceGuard()
    {
        var isolatedId = Environment.GetEnvironmentVariable("MOXI_ISOLATED_INSTANCE");
        var name = string.IsNullOrWhiteSpace(isolatedId)
            ? MutexName
            : $"{MutexName}.{SanitizeSegment(isolatedId)}";
        _mutex = new Mutex(initiallyOwned: true, name, out _ownsMutex);
    }

    private static string SanitizeSegment(string value)
    {
        Span<char> buffer = stackalloc char[Math.Min(value.Length, 32)];
        var count = 0;
        foreach (var ch in value)
        {
            if (count >= buffer.Length)
            {
                break;
            }

            if (char.IsLetterOrDigit(ch) || ch is '-' or '_')
            {
                buffer[count++] = ch;
            }
        }

        return count > 0 ? new string(buffer[..count]) : "isolated";
    }

    public bool IsPrimaryInstance => _ownsMutex;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_ownsMutex)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
        _disposed = true;
    }
}
