using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Notes;

namespace Moxi.App.ViewModels;

/// <summary>
/// Observable row item for a note in the Quick Notes list.
/// </summary>
public sealed class NoteListItemViewModel
{
    public NoteListItemViewModel(Note note, DateTimeOffset nowUtc)
    {
        Note = note;
        TimestampText = NoteTimestampFormatter.FormatRelative(note.UpdatedAtUtc, nowUtc);
    }

    public Note Note { get; }

    public Guid Id => Note.Id;

    public string Title => Note.Title;

    public string Preview => Note.Preview;

    public bool HasPreview => !string.IsNullOrEmpty(Note.Preview);

    public bool IsPinned => Note.IsPinned;

    public string TimestampText { get; }
}

/// <summary>
/// View model driving Moxi's local-first, debounced-autosave Quick Notes widget.
/// Protects against stale saves, never silently overwrites corrupted storage,
/// and never logs note contents.
/// </summary>
public sealed partial class NotesViewModel : ObservableObject, IDisposable
{
    private readonly NoteBook _collection;
    private readonly INoteStore _store;
    private readonly int _autosaveDebounceMs;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _debounceCts;
    private long _editRevision;
    private long _savedRevision;
    private bool _isLoaded;
    private bool _isCorruptedBlocked;
    private bool _suppressContentCallback;
    private bool _disposed;
    private Note? _lastDeletedNote;

    [ObservableProperty]
    private bool _isEditing;

    [ObservableProperty]
    private bool _isEmpty = true;

    [ObservableProperty]
    private bool _hasNotes;

    [ObservableProperty]
    private bool _hasNoSearchResults;

    [ObservableProperty]
    private bool _isConfirmingDelete;

    [ObservableProperty]
    private bool _canUndoDelete;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private Guid? _activeNoteId;

    [ObservableProperty]
    private string _editorText = string.Empty;

    [ObservableProperty]
    private bool _activeNotePinned;

    [ObservableProperty]
    private string _characterCountText = "0 characters";

    [ObservableProperty]
    private string _footerCountText = "0 notes";

    [ObservableProperty]
    private NoteSaveState _saveState = NoteSaveState.Idle;

    [ObservableProperty]
    private string _saveStatusText = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    [ObservableProperty]
    private bool _hasError;

    [ObservableProperty]
    private bool _hasFeedback;

    [ObservableProperty]
    private string _feedbackText = string.Empty;

    public NotesViewModel(
        NoteBook collection,
        INoteStore store,
        int autosaveDebounceMs = NoteOptions.DefaultAutosaveDebounceMs)
    {
        _collection = collection;
        _store = store;
        _autosaveDebounceMs = Math.Max(0, autosaveDebounceMs);
    }

    public ObservableCollection<NoteListItemViewModel> VisibleNotes { get; } = [];

    public int MaxNotes => _collection.MaxNotes;

    public int MaxCharactersPerNote => _collection.MaxCharactersPerNote;

    public bool IsDirty => Volatile.Read(ref _editRevision) != Volatile.Read(ref _savedRevision);

    public event EventHandler<string>? CopyRequested;

    partial void OnSearchQueryChanged(string value) => RefreshList();

    partial void OnEditorTextChanged(string value)
    {
        UpdateCharacterCount(value);

        if (_suppressContentCallback || !IsEditing || ActiveNoteId is not Guid id)
        {
            return;
        }

        if (value.Length > _collection.MaxCharactersPerNote)
        {
            SetError($"Character limit reached ({_collection.MaxCharactersPerNote:N0} max). Changes not saved.");
            SetSaveState(NoteSaveState.Error, "Limit exceeded");
            return;
        }

        ClearError();
        var (updated, error) = _collection.TryUpdate(id, value, DateTimeOffset.UtcNow);
        if (updated is null)
        {
            SetError(error ?? "Unable to update note.");
            return;
        }

        Interlocked.Increment(ref _editRevision);
        RefreshList();
        ScheduleDebouncedSave();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_isLoaded || _disposed)
        {
            return;
        }

        var result = await _store.LoadAsync(cancellationToken);
        _isLoaded = true;

        if (result.WasCorrupted)
        {
            _isCorruptedBlocked = true;
            SetError(result.ErrorMessage ?? "Notes storage is corrupted. Original file preserved.");
            SetSaveState(NoteSaveState.Error, "Storage error");
        }
        else
        {
            _collection.LoadFrom(result.Notes);
        }

        RefreshList();
    }

    public void RefreshList()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var sorted = _collection.GetAllSorted();
        var filtered = NoteSearchService.Filter(sorted, SearchQuery);

        VisibleNotes.Clear();
        for (var i = 0; i < filtered.Count; i++)
        {
            VisibleNotes.Add(new NoteListItemViewModel(filtered[i], nowUtc));
        }

        HasNotes = sorted.Count > 0;
        IsEmpty = !HasNotes;
        HasNoSearchResults = HasNotes && filtered.Count == 0;
        FooterCountText = sorted.Count == 1 ? "1 note" : $"{sorted.Count} notes";
    }

    [RelayCommand]
    public async Task CreateNoteAsync()
    {
        await FlushPendingSaveAsync();
        ClearError();
        ClearFeedback();
        IsConfirmingDelete = false;

        var (note, error) = _collection.TryCreate(DateTimeOffset.UtcNow);
        if (note is null)
        {
            SetError(error ?? "Unable to create note.");
            return;
        }

        OpenNoteInternal(note);
        Interlocked.Increment(ref _editRevision);
        RefreshList();
        ScheduleDebouncedSave();
    }

    [RelayCommand]
    public async Task OpenNoteAsync(NoteListItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        await FlushPendingSaveAsync();
        ClearError();
        ClearFeedback();
        IsConfirmingDelete = false;

        var latest = _collection.GetById(item.Id);
        if (latest is not null)
        {
            OpenNoteInternal(latest);
        }
    }

    [RelayCommand]
    public async Task BackToListAsync()
    {
        await FlushPendingSaveAsync();
        IsConfirmingDelete = false;
        IsEditing = false;
        ActiveNoteId = null;
        RefreshList();
    }

    [RelayCommand]
    public async Task SaveNowAsync()
    {
        CancelDebounce();
        await FlushPendingSaveAsync();
    }

    [RelayCommand]
    private async Task TogglePinActiveNoteAsync()
    {
        if (ActiveNoteId is not Guid id)
        {
            return;
        }

        var updated = _collection.TogglePin(id, DateTimeOffset.UtcNow);
        if (updated is null)
        {
            return;
        }

        ActiveNotePinned = updated.IsPinned;
        Interlocked.Increment(ref _editRevision);
        RefreshList();
        await FlushPendingSaveAsync();
    }

    [RelayCommand]
    private async Task TogglePinItemAsync(NoteListItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        var updated = _collection.TogglePin(item.Id, DateTimeOffset.UtcNow);
        if (updated is null)
        {
            return;
        }

        if (ActiveNoteId == updated.Id)
        {
            ActiveNotePinned = updated.IsPinned;
        }

        Interlocked.Increment(ref _editRevision);
        RefreshList();
        await FlushPendingSaveAsync();
    }

    [RelayCommand]
    private void CopyActiveNote()
    {
        if (string.IsNullOrEmpty(EditorText))
        {
            return;
        }

        CopyRequested?.Invoke(this, EditorText);
        ShowFeedback("Copied");
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (ActiveNoteId is null)
        {
            return;
        }

        IsConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelDelete() => IsConfirmingDelete = false;

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        if (ActiveNoteId is not Guid id)
        {
            IsConfirmingDelete = false;
            return;
        }

        CancelDebounce();
        _lastDeletedNote = _collection.GetById(id);
        _collection.Delete(id);
        CanUndoDelete = _lastDeletedNote is not null;
        IsConfirmingDelete = false;
        IsEditing = false;
        ActiveNoteId = null;
        _suppressContentCallback = true;
        EditorText = string.Empty;
        _suppressContentCallback = false;

        Interlocked.Increment(ref _editRevision);
        RefreshList();
        ShowFeedback("Note deleted");
        await FlushPendingSaveAsync();
    }

    [RelayCommand]
    private async Task UndoDeleteAsync()
    {
        if (_lastDeletedNote is null)
        {
            return;
        }

        var note = _lastDeletedNote;
        _lastDeletedNote = null;
        CanUndoDelete = false;
        _collection.Restore(note);
        Interlocked.Increment(ref _editRevision);
        RefreshList();
        ShowFeedback("Note restored");
        await FlushPendingSaveAsync();
    }

    public async Task FlushPendingSaveAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _isCorruptedBlocked || !IsDirty)
        {
            return;
        }

        CancelDebounce();
        await _saveGate.WaitAsync(cancellationToken);
        try
        {
            while (!_disposed && !_isCorruptedBlocked)
            {
                var targetRevision = Volatile.Read(ref _editRevision);
                if (targetRevision == Volatile.Read(ref _savedRevision))
                {
                    return;
                }

                SetSaveState(NoteSaveState.Saving, "Saving…");
                var snapshot = _collection.GetAllSorted();
                await _store.SaveAsync(snapshot, cancellationToken);
                Volatile.Write(ref _savedRevision, targetRevision);

                if (Volatile.Read(ref _editRevision) == targetRevision)
                {
                    ClearError();
                    SetSaveState(NoteSaveState.Saved, "Saved");
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Keep dirty state so edits are not falsely marked Saved.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            SetError("Could not save notes locally.");
            SetSaveState(NoteSaveState.Error, "Save failed");
        }
        finally
        {
            _saveGate.Release();
        }
    }

    public void SetSaveState(NoteSaveState state, string label)
    {
        SaveState = state;
        SaveStatusText = label;
    }

    public void SetError(string message)
    {
        ErrorMessage = message;
        HasError = !string.IsNullOrEmpty(message);
    }

    public void ClearError()
    {
        ErrorMessage = string.Empty;
        HasError = false;
    }

    public void ShowFeedback(string message)
    {
        FeedbackText = message;
        HasFeedback = !string.IsNullOrEmpty(message);
    }

    public void ClearFeedback()
    {
        FeedbackText = string.Empty;
        HasFeedback = false;
    }

    private void OpenNoteInternal(Note note)
    {
        _suppressContentCallback = true;
        ActiveNoteId = note.Id;
        ActiveNotePinned = note.IsPinned;
        EditorText = note.Content;
        UpdateCharacterCount(note.Content);
        _suppressContentCallback = false;
        IsEditing = true;
        if (!_isCorruptedBlocked)
        {
            SetSaveState(NoteSaveState.Saved, "Saved");
        }
    }

    private void UpdateCharacterCount(string text)
    {
        var len = text?.Length ?? 0;
        CharacterCountText = len == 1 ? "1 character" : $"{len:N0} characters";
    }

    private void ScheduleDebouncedSave()
    {
        CancelDebounce();
        if (_isCorruptedBlocked || _disposed)
        {
            return;
        }

        SetSaveState(NoteSaveState.Saving, "Saving…");
        var cts = new CancellationTokenSource();
        _debounceCts = cts;
        var token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                if (_autosaveDebounceMs > 0)
                {
                    await Task.Delay(_autosaveDebounceMs, token);
                }

                await FlushPendingSaveAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Superseded by newer keystroke or explicit flush.
            }
        }, token);
    }

    private void CancelDebounce()
    {
        var cts = Interlocked.Exchange(ref _debounceCts, null);
        if (cts is not null)
        {
            cts.Cancel();
            cts.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelDebounce();
        _saveGate.Dispose();
    }
}
