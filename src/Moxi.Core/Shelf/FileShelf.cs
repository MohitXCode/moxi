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

    public FileShelf(ShelfOptions? options = null)
    {
        _options = options ?? new ShelfOptions();
    }

    public int MaxItems => _options.MaxItems;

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
                    addedAtUtc));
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
            _items.Clear();
        }
    }

    public void RefreshStatuses(IShellFileService shellFileService)
    {
        ArgumentNullException.ThrowIfNull(shellFileService);

        lock (_gate)
        {
            for (var i = 0; i < _items.Count; i++)
            {
                var current = _items[i];
                var meta = shellFileService.InspectPath(current.FullPath);
                if (meta is null)
                {
                    _items[i] = current with { Status = ShelfItemStatus.Unavailable, SizeBytes = null };
                }
                else
                {
                    _items[i] = current with
                    {
                        Status = meta.Status,
                        SizeBytes = meta.SizeBytes,
                        IsDirectory = meta.IsDirectory,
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
