namespace Moxi.Core.Notes;

/// <summary>
/// Thread-safe domain collection enforcing note count and character limits without silent truncation.
/// </summary>
public sealed class NoteBook
{
    private readonly Lock _gate = new();
    private readonly List<Note> _notes = [];
    private readonly NoteOptions _options;

    public NoteBook(NoteOptions? options = null)
    {
        _options = options ?? new NoteOptions();
    }

    public int MaxNotes => _options.MaxNotes;

    public int MaxCharactersPerNote => _options.MaxCharactersPerNote;

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _notes.Count;
            }
        }
    }

    public void LoadFrom(IEnumerable<Note> notes)
    {
        ArgumentNullException.ThrowIfNull(notes);

        lock (_gate)
        {
            _notes.Clear();
            foreach (var note in notes)
            {
                if (_notes.Count >= _options.MaxNotes)
                {
                    break;
                }

                if (note.Content.Length <= _options.MaxCharactersPerNote)
                {
                    _notes.Add(note);
                }
            }
        }
    }

    public IReadOnlyList<Note> GetAllSorted()
    {
        lock (_gate)
        {
            return _notes
                .OrderByDescending(static n => n.IsPinned)
                .ThenByDescending(static n => n.UpdatedAtUtc)
                .ThenBy(static n => n.Id)
                .ToArray();
        }
    }

    public Note? GetById(Guid id)
    {
        lock (_gate)
        {
            return _notes.Find(n => n.Id == id);
        }
    }

    public (Note? Note, string? Error) TryCreate(DateTimeOffset nowUtc, string initialContent = "")
    {
        if (initialContent.Length > _options.MaxCharactersPerNote)
        {
            return (null, $"Notes are limited to {_options.MaxCharactersPerNote:N0} characters.");
        }

        lock (_gate)
        {
            if (_notes.Count >= _options.MaxNotes)
            {
                return (null, $"Note limit reached ({_options.MaxNotes}/{_options.MaxNotes}).");
            }

            var note = new Note(Guid.NewGuid(), initialContent, IsPinned: false, nowUtc, nowUtc);
            _notes.Add(note);
            return (note, null);
        }
    }

    public (Note? Note, string? Error) TryUpdate(Guid id, string content, DateTimeOffset nowUtc)
    {
        if (content.Length > _options.MaxCharactersPerNote)
        {
            return (null, $"Notes are limited to {_options.MaxCharactersPerNote:N0} characters.");
        }

        lock (_gate)
        {
            var index = _notes.FindIndex(n => n.Id == id);
            if (index < 0)
            {
                return (null, "Note no longer exists.");
            }

            var existing = _notes[index];
            var updated = existing with
            {
                Content = content,
                UpdatedAtUtc = nowUtc,
            };
            _notes[index] = updated;
            return (updated, null);
        }
    }

    public Note? TogglePin(Guid id, DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            var index = _notes.FindIndex(n => n.Id == id);
            if (index < 0)
            {
                return null;
            }

            var updated = _notes[index] with
            {
                IsPinned = !_notes[index].IsPinned,
                UpdatedAtUtc = nowUtc,
            };
            _notes[index] = updated;
            return updated;
        }
    }

    public bool Delete(Guid id)
    {
        lock (_gate)
        {
            var index = _notes.FindIndex(n => n.Id == id);
            if (index < 0)
            {
                return false;
            }

            _notes.RemoveAt(index);
            return true;
        }
    }

    public void Restore(Note note)
    {
        ArgumentNullException.ThrowIfNull(note);

        lock (_gate)
        {
            if (_notes.Count >= _options.MaxNotes || _notes.Any(n => n.Id == note.Id))
            {
                return;
            }

            _notes.Add(note);
        }
    }
}
