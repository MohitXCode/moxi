namespace Moxi.Core.Clipboard;

/// <summary>
/// Thread-safe, memory-only clipboard history with duplicate promotion, pinning, search,
/// and bounded entry and total-character limits. Never persists contents to disk.
/// </summary>
public sealed class ClipboardHistory
{
    private readonly Lock _gate = new();
    private readonly List<ClipboardEntry> _entries = [];
    private readonly ClipboardOptions _options;

    public ClipboardHistory(ClipboardOptions? options = null)
    {
        _options = options ?? new ClipboardOptions();
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public int TotalCharacters
    {
        get
        {
            lock (_gate)
            {
                var total = 0;
                for (var i = 0; i < _entries.Count; i++)
                {
                    total += _entries[i].Text.Length;
                }

                return total;
            }
        }
    }

    public ClipboardEntry? Add(string text, DateTimeOffset copiedAtUtc, bool isExcludedBySource = false, bool canIncludeInHistory = true)
    {
        if (!ClipboardContentPolicy.IsEligible(text, isExcludedBySource, canIncludeInHistory, _options))
        {
            return null;
        }

        lock (_gate)
        {
            // Promote duplicate entry to the top while preserving pinned state.
            var existingIndex = _entries.FindIndex(e => string.Equals(e.Text, text, StringComparison.Ordinal));
            ClipboardEntry entry;
            if (existingIndex >= 0)
            {
                var existing = _entries[existingIndex];
                _entries.RemoveAt(existingIndex);
                entry = existing with { CopiedAtUtc = copiedAtUtc };
            }
            else
            {
                entry = new ClipboardEntry(Guid.NewGuid(), text, copiedAtUtc);
            }

            _entries.Insert(0, entry);
            TrimToLimits();
            return entry;
        }
    }

    public IReadOnlyList<ClipboardEntry> GetAll() => Search(null);

    public IReadOnlyList<ClipboardEntry> Search(string? query)
    {
        lock (_gate)
        {
            IEnumerable<ClipboardEntry> items = _entries;
            if (!string.IsNullOrWhiteSpace(query))
            {
                var trimmed = query.Trim();
                items = items.Where(e => e.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
            }

            return items
                .OrderByDescending(static e => e.IsPinned)
                .ThenByDescending(static e => e.CopiedAtUtc)
                .ToArray();
        }
    }

    public bool TogglePin(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return false;
            }

            var updated = _entries[index] with { IsPinned = !_entries[index].IsPinned };
            _entries[index] = updated;
            return updated.IsPinned;
        }
    }

    public bool Remove(Guid id)
    {
        lock (_gate)
        {
            var index = _entries.FindIndex(e => e.Id == id);
            if (index < 0)
            {
                return false;
            }

            _entries.RemoveAt(index);
            return true;
        }
    }

    public void Clear(bool includePinned = false)
    {
        lock (_gate)
        {
            if (includePinned)
            {
                _entries.Clear();
            }
            else
            {
                _entries.RemoveAll(static e => !e.IsPinned);
            }
        }
    }

    private void TrimToLimits()
    {
        while (_entries.Count > _options.MaxEntries && RemoveOldestUnpinned())
        {
        }

        while (GetTotalCharsUnsafe() > _options.MaxTotalCharacters && RemoveOldestUnpinned())
        {
        }
    }

    private bool RemoveOldestUnpinned()
    {
        for (var i = _entries.Count - 1; i >= 0; i--)
        {
            if (!_entries[i].IsPinned)
            {
                _entries.RemoveAt(i);
                return true;
            }
        }

        return false;
    }

    private int GetTotalCharsUnsafe()
    {
        var total = 0;
        for (var i = 0; i < _entries.Count; i++)
        {
            total += _entries[i].Text.Length;
        }

        return total;
    }
}
