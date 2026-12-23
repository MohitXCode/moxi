namespace Moxi.Platform.Windows;

/// <summary>
/// Prevents duplicate Moxi instances from running simultaneously against the same configuration store.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private readonly Mutex _mutex;
    private readonly bool _ownsMutex;
    private bool _disposed;

    public SingleInstanceGuard(WindowsAppPaths? appPaths = null)
    {
        var paths = appPaths ?? new WindowsAppPaths();
        MutexName = paths.SingleInstanceMutexName;
        _mutex = new Mutex(initiallyOwned: true, MutexName, out _ownsMutex);
    }

    public string MutexName { get; }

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
