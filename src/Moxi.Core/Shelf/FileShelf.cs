namespace Moxi.Core.Shelf;

/// <summary>
/// Thread-safe, memory-only temporary collection of local file and folder references.
/// Never copies, moves, deletes, modifies, or reads original files.
/// </summary>
public sealed class FileShelf
{
    private readonly Lock _gate = new();
    private readonly List<ShelfItem> _items = [];
    private readonly ShelfOptions _options;
    private long _clearGeneration;

    public FileShelf(ShelfOptions? options = null)
    {
        _options = options ?? new ShelfOptions();
    }

    public int MaxItems => _options.MaxItems;

    public long ClearGeneration
    {
        get
        {
            lock (_gate)
            {
                return _clearGeneration;
            }
        }
    }

    public HashSet<Guid> GetActiveItemIds()
    {
        lock (_gate)
        {
            return _items.Select(static i => i.Id).ToHashSet();
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _items.Count;
            }
        }
    }

    public IReadOnlyList<ShelfItem> GetAll()
    {
        lock (_gate)
        {
            return _items.ToArray();
        }
    }

    public ShelfAddResult AddRange(IEnumerable<string> paths, IShellFileService shellFileService, DateTimeOffset addedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(shellFileService);

        var added = 0;
        var duplicates = 0;
        var rejected = 0;
        var capacitySkipped = 0;

        lock (_gate)
        {
            foreach (var rawPath in paths)
            {
                if (string.IsNullOrWhiteSpace(rawPath) || IsUncOrDevicePath(rawPath))
                {
                    rejected++;
                    continue;
                }

                var meta = shellFileService.InspectPath(rawPath);
                if (meta is null || meta.Status == ShelfItemStatus.UnsupportedLocation)
                {
                    rejected++;
                    continue;
                }

                var exists = _items.Any(item =>
                    string.Equals(item.FullPath, meta.NormalizedPath, StringComparison.OrdinalIgnoreCase));
                if (exists)
                {
                    duplicates++;
                    continue;
                }

                if (_items.Count >= _options.MaxItems)
                {
                    capacitySkipped++;
                    continue;
                }

                _items.Add(new ShelfItem(
                    Guid.NewGuid(),
                    meta.NormalizedPath,
                    meta.FileName,
                    meta.Extension,
                    meta.IsDirectory,
                    meta.SizeBytes,
                    meta.Status,
                    addedAtUtc,
                    meta.UnavailableReason));
                added++;
            }
        }

        return new ShelfAddResult(added, duplicates, rejected, capacitySkipped);
    }

    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            var index = _items.FindIndex(item => item.Id == id);
            if (index < 0)
            {
                return false;
            }

            _items.RemoveAt(index);
            return true;
        }
    }

    public int RemoveMany(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var set = ids.ToHashSet();
        if (set.Count == 0)
        {
            return 0;
        }

        lock (_gate)
        {
            return _items.RemoveAll(item => set.Contains(item.Id));
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _clearGeneration++;
            _items.Clear();
        }
    }

    public IReadOnlySet<string> GetNormalizedPathSet()
    {
        lock (_gate)
        {
            return _items
                .Select(static i => i.FullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Asynchronously inspects eligible paths with bounded concurrency outside collection locks,
    /// then commits accepted entries in deterministic input order without exceeding <see cref="MaxItems"/>.
    /// Stops scheduling inspections once remaining shelf capacity is filled.
    /// </summary>
    public async Task<ShelfAddResult> AddRangeAsync(
        IEnumerable<string> paths,
        IShellFileService shellFileService,
        DateTimeOffset addedAtUtc,
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(shellFileService);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);

        var inputList = paths as IList<string> ?? paths.ToList();
        if (inputList.Count == 0)
        {
            return new ShelfAddResult(0, 0, 0, 0);
        }

        HashSet<string> existingSnapshot;
        int remainingSlots;
        long startGeneration;
        lock (_gate)
        {
            startGeneration = _clearGeneration;
            existingSnapshot = _items
                .Select(static i => i.FullPath)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            remainingSlots = Math.Max(0, _options.MaxItems - _items.Count);
        }

        var duplicates = 0;
        var rejected = 0;
        var capacitySkipped = 0;
        var seenInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(int Index, string RawPath)>();

        for (var i = 0; i < inputList.Count; i++)
        {
            var rawPath = inputList[i];
            if (string.IsNullOrWhiteSpace(rawPath) || IsUncOrDevicePath(rawPath))
            {
                rejected++;
                continue;
            }

            var trimmed = rawPath.Trim();
            if (existingSnapshot.Contains(trimmed) || !seenInBatch.Add(trimmed))
            {
                duplicates++;
                continue;
            }

            if (remainingSlots <= 0)
            {
                capacitySkipped++;
                continue;
            }

            candidates.Add((i, trimmed));
        }

        if (candidates.Count == 0)
        {
            return new ShelfAddResult(0, duplicates, rejected, capacitySkipped);
        }

        var inspected = new ShellPathMetadata?[candidates.Count];
        var skippedForCapacity = new bool[candidates.Count];
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var validAcceptedCount = 0;

        var tasks = candidates.Select(async (candidate, idx) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Avoid unnecessary filesystem calls once we have already found enough eligible entries.
                if (Volatile.Read(ref validAcceptedCount) >= remainingSlots)
                {
                    skippedForCapacity[idx] = true;
                    return;
                }

                var meta = await Task.Run(() => shellFileService.InspectPath(candidate.RawPath), cancellationToken)
                    .ConfigureAwait(false);
                inspected[idx] = meta;
                if (meta is not null && meta.Status != ShelfItemStatus.UnsupportedLocation)
                {
                    Interlocked.Increment(ref validAcceptedCount);
                }
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var added = 0;
        lock (_gate)
        {
            if (_clearGeneration != startGeneration)
            {
                // Shelf was cleared while inspection was in flight — discard stale additions.
                return new ShelfAddResult(0, 0, 0, 0, WasInvalidated: true);
            }

            for (var i = 0; i < candidates.Count; i++)
            {
                if (skippedForCapacity[i])
                {
                    capacitySkipped++;
                    continue;
                }

                var meta = inspected[i];
                if (meta is null)
                {
                    rejected++;
                    continue;
                }

                if (meta.Status == ShelfItemStatus.UnsupportedLocation)
                {
                    rejected++;
                    continue;
                }

                var exists = _items.Any(item =>
                    string.Equals(item.FullPath, meta.NormalizedPath, StringComparison.OrdinalIgnoreCase));
                if (exists)
                {
                    duplicates++;
                    continue;
                }

                if (_items.Count >= _options.MaxItems)
                {
                    capacitySkipped++;
                    continue;
                }

                _items.Add(new ShelfItem(
                    Guid.NewGuid(),
                    meta.NormalizedPath,
                    meta.FileName,
                    meta.Extension,
                    meta.IsDirectory,
                    meta.SizeBytes,
                    meta.Status,
                    addedAtUtc,
                    meta.UnavailableReason));
                added++;
            }
        }

        return new ShelfAddResult(added, duplicates, rejected, capacitySkipped);
    }

    public void RefreshStatuses(IShellFileService shellFileService)
    {
        ArgumentNullException.ThrowIfNull(shellFileService);

        ShelfItem[] snapshot;
        lock (_gate)
        {
            snapshot = _items.ToArray();
        }

        var updates = new (Guid Id, ShellPathMetadata? Meta)[snapshot.Length];
        for (var i = 0; i < snapshot.Length; i++)
        {
            updates[i] = (snapshot[i].Id, shellFileService.InspectPath(snapshot[i].FullPath));
        }

        ApplyStatusUpdates(updates);
    }

    /// <summary>
    /// Asynchronously refreshes availability status outside collection locks with bounded concurrency.
    /// Entries removed while inspection is in flight are never restored.
    /// </summary>
    public async Task RefreshStatusesAsync(
        IShellFileService shellFileService,
        int maxConcurrency = 4,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(shellFileService);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxConcurrency, 1);

        ShelfItem[] snapshot;
        lock (_gate)
        {
            snapshot = _items.ToArray();
        }

        if (snapshot.Length == 0)
        {
            return;
        }

        var updates = new (Guid Id, ShellPathMetadata? Meta)[snapshot.Length];
        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);

        var tasks = snapshot.Select(async (item, idx) =>
        {
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                var meta = await Task.Run(() => shellFileService.InspectPath(item.FullPath), cancellationToken)
                    .ConfigureAwait(false);
                updates[idx] = (item.Id, meta);
            }
            finally
            {
                gate.Release();
            }
        });

        await Task.WhenAll(tasks).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        ApplyStatusUpdates(updates);
    }

    private void ApplyStatusUpdates((Guid Id, ShellPathMetadata? Meta)[] updates)
    {
        lock (_gate)
        {
            for (var i = 0; i < updates.Length; i++)
            {
                var (id, meta) = updates[i];
                var index = _items.FindIndex(item => item.Id == id);
                if (index < 0)
                {
                    // Entry was removed while inspecting — never restore it.
                    continue;
                }

                var current = _items[index];
                if (meta is null)
                {
                    _items[index] = current with
                    {
                        Status = ShelfItemStatus.Unavailable,
                        SizeBytes = null,
                        UnavailableReason = ShelfUnavailableReason.Missing,
                    };
                }
                else
                {
                    _items[index] = current with
                    {
                        Status = meta.Status,
                        SizeBytes = meta.SizeBytes,
                        IsDirectory = meta.IsDirectory,
                        UnavailableReason = meta.UnavailableReason,
                    };
                }
            }
        }
    }

    /// <summary>
    /// Rejects UNC paths (\\server\share) and Win32 device paths (\\.\, \\?\) before touching the filesystem.
    /// </summary>
    public static bool IsUncOrDevicePath(string path)
    {
        var trimmed = path.TrimStart();
        return trimmed.StartsWith(@"\\", StringComparison.Ordinal) ||
               trimmed.StartsWith("//", StringComparison.Ordinal);
    }
}
