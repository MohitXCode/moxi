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
        _mutex = new Mutex(initiallyOwned: true, MutexName, out _ownsMutex);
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
