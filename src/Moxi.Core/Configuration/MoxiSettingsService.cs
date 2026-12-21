namespace Moxi.Core.Configuration;

/// <summary>
/// Serializes settings reads and updates around a single authoritative <see cref="MoxiSettings"/> snapshot.
/// Prevents concurrent widget updates from overwriting unrelated preferences.
/// </summary>
public sealed class MoxiSettingsService : IDisposable
{
    private readonly ISettingsStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MoxiSettings _current = new();
    private bool _loaded;
    private bool _disposed;

    public MoxiSettingsService(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public event EventHandler<MoxiSettings>? SettingsChanged;

    public MoxiSettings Current
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Volatile.Read(ref _current);
        }
    }

    public async Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _current, loaded);
            _loaded = true;
            SettingsChanged?.Invoke(this, loaded);
            return loaded;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Applies <paramref name="updater"/> to the latest authoritative settings snapshot and persists atomically.
    /// The in-memory snapshot is updated and broadcast only after persistence succeeds.
    /// </summary>
    public async Task<MoxiSettings> UpdateAsync(
        Func<MoxiSettings, MoxiSettings> updater,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_loaded)
            {
                var loaded = await _store.LoadAsync(cancellationToken).ConfigureAwait(false);
                Volatile.Write(ref _current, loaded);
                _loaded = true;
            }

            var updated = updater(_current);
            await _store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _current, updated);
            SettingsChanged?.Invoke(this, updated);
            return updated;
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }
}
