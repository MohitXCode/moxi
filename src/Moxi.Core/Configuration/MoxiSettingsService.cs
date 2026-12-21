namespace Moxi.Core.Configuration;

/// <summary>
/// Serializes settings reads and updates around a single authoritative <see cref="MoxiSettings"/> snapshot.
/// Prevents concurrent widget updates from overwriting unrelated preferences, skips no-op writes,
/// and raises <see cref="SettingsChanged"/> outside the lock to prevent reentrancy deadlocks.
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

        MoxiSettings loaded;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            loaded = SettingsValidator.Normalize(await _store.LoadAsync(cancellationToken).ConfigureAwait(false));
            Volatile.Write(ref _current, loaded);
            _loaded = true;
        }
        finally
        {
            _gate.Release();
        }

        SettingsChanged?.Invoke(this, loaded);
        return loaded;
    }

    /// <summary>
    /// Applies <paramref name="updater"/> to the latest authoritative settings snapshot and persists atomically.
    /// Skips persistence when values are unchanged. Broadcasts outside the lock only after persistence succeeds.
    /// </summary>
    public async Task<MoxiSettings> UpdateAsync(
        Func<MoxiSettings, MoxiSettings> updater,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ObjectDisposedException.ThrowIf(_disposed, this);

        MoxiSettings updated;
        var changed = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_loaded)
            {
                var loaded = SettingsValidator.Normalize(await _store.LoadAsync(cancellationToken).ConfigureAwait(false));
                Volatile.Write(ref _current, loaded);
                _loaded = true;
            }

            updated = SettingsValidator.Normalize(updater(_current));
            if (updated == _current)
            {
                return updated;
            }

            await _store.SaveAsync(updated, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _current, updated);
            changed = true;
        }
        finally
        {
            _gate.Release();
        }

        if (changed)
        {
            SettingsChanged?.Invoke(this, updated);
        }

        return updated;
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
