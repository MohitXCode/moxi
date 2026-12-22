namespace Moxi.Core.Configuration;

/// <summary>
/// Serializes settings reads and updates around a single authoritative <see cref="MoxiSettings"/> snapshot.
/// Prevents concurrent widget updates from overwriting unrelated preferences, protects read-only recovery
/// states from unsafe overwrites, skips no-op writes, and raises <see cref="SettingsChanged"/> outside the lock.
/// </summary>
public sealed class MoxiSettingsService : IDisposable
{
    private readonly ISettingsStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private MoxiSettings _current = new();
    private SettingsLoadState _loadState = SettingsLoadState.DefaultLoaded;
    private bool _loaded;
    private bool _disposed;

    public MoxiSettingsService(ISettingsStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    public event EventHandler<MoxiSettings>? SettingsChanged;

    public event EventHandler<SettingsLoadState>? LoadStateChanged;

    public MoxiSettings Current
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Volatile.Read(ref _current);
        }
    }

    public SettingsLoadState LoadState
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return Volatile.Read(ref _loadState);
        }
    }

    public bool IsReadOnly => LoadState.IsReadOnly;

    public bool IsLoaded => Volatile.Read(ref _loaded);

    /// <summary>
    /// Returns the already-loaded settings snapshot if available, avoiding duplicate disk reads at startup.
    /// </summary>
    public Task<MoxiSettings> EnsureLoadedAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return IsLoaded ? Task.FromResult(Current) : LoadAsync(cancellationToken);
    }

    public async Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        MoxiSettings loaded;
        SettingsLoadState state;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            loaded = SettingsValidator.Normalize(await _store.LoadAsync(cancellationToken).ConfigureAwait(false));
            state = _store is JsonSettingsStore jsonStore ? jsonStore.LastLoadState : SettingsLoadState.DefaultLoaded;
            Volatile.Write(ref _current, loaded);
            Volatile.Write(ref _loadState, state);
            _loaded = true;
        }
        finally
        {
            _gate.Release();
        }

        LoadStateChanged?.Invoke(this, state);
        SettingsChanged?.Invoke(this, loaded);
        return loaded;
    }

    public Task<MoxiSettings> RetryLoadAsync(CancellationToken cancellationToken = default) => LoadAsync(cancellationToken);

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
        SettingsLoadState? changedState = null;
        var changed = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_loaded)
            {
                var loaded = SettingsValidator.Normalize(await _store.LoadAsync(cancellationToken).ConfigureAwait(false));
                var state = _store is JsonSettingsStore jsonStore ? jsonStore.LastLoadState : SettingsLoadState.DefaultLoaded;
                Volatile.Write(ref _current, loaded);
                Volatile.Write(ref _loadState, state);
                changedState = state;
                _loaded = true;
            }

            if (_loadState.IsReadOnly)
            {
                throw new SettingsReadOnlyException(_loadState.Message ?? "Settings are in read-only recovery mode.");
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

        if (changedState is not null)
        {
            LoadStateChanged?.Invoke(this, changedState);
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
