using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Moxi.Core.Notes;
using Moxi.Core.Privacy;

namespace Moxi.App.ViewModels;

/// <summary>
/// Observable row item for a note in the Quick Notes list.
/// </summary>
public sealed partial class NoteListItemViewModel : ObservableObject
{
    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private Note _note;

    [ObservableProperty]
    private string _timestampText;

    [ObservableProperty]
    private bool _showSectionHeader;

    [ObservableProperty]
    private string _sectionHeaderText = string.Empty;

    public NoteListItemViewModel(Note note, DateTimeOffset nowUtc)
    {
        _note = note;
        _timestampText = NoteTimestampFormatter.FormatRelative(note.UpdatedAtUtc, nowUtc);
    }

    public Guid Id => Note.Id;

    public string Title => Note.Title;

    public string Preview => Note.Preview;

    public bool HasPreview => !string.IsNullOrEmpty(Note.Preview);

    public bool IsPinned => Note.IsPinned;

    public void Update(Note note, DateTimeOffset nowUtc, bool showSectionHeader, string sectionHeaderText)
    {
        var prev = Note;
        if (!ReferenceEquals(prev, note) && prev != note)
        {
            Note = note;
            if (!string.Equals(prev.Title, note.Title, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(Title));
            }

            if (!string.Equals(prev.Preview, note.Preview, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(Preview));
                OnPropertyChanged(nameof(HasPreview));
            }

            if (prev.IsPinned != note.IsPinned)
            {
                OnPropertyChanged(nameof(IsPinned));
            }
        }

        TimestampText = NoteTimestampFormatter.FormatRelative(note.UpdatedAtUtc, nowUtc);
        ShowSectionHeader = showSectionHeader;
        SectionHeaderText = sectionHeaderText;
    }
}

/// <summary>
/// View model driving Moxi's local-first, debounced-autosave Quick Notes widget.
/// Separates debounce cancellation from active saves so scheduled autosaves never cancel themselves,
/// never silently overwrites corrupted storage, and never logs note contents.
/// </summary>
public sealed partial class NotesViewModel : ObservableObject, IDisposable
{
    private readonly NoteBook _collection;
    private readonly INoteStore _store;
    private readonly int _autosaveDebounceMs;
    private readonly SynchronizationContext? _uiContext;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _debounceCts;
    private readonly CancellationTokenSource _disposeCts = new();
    private long _editRevision;
    private long _savedRevision;
    private bool _isLoaded;
    private bool _isLoadInFlight;
    private bool _suppressContentCallback;
    private bool _disposed;
    private Note? _lastDeletedNote;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditActiveNote))]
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
    [NotifyPropertyChangedFor(nameof(CanCreateOrEdit))]
    [NotifyPropertyChangedFor(nameof(CanEditActiveNote))]
    private bool _isStorageBlocked;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateOrEdit))]
    [NotifyPropertyChangedFor(nameof(CanEditActiveNote))]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isOverCharacterLimit;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanEditActiveNote))]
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

    [ObservableProperty]
    private int _selectedIndex = -1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateOrEdit))]
    [NotifyPropertyChangedFor(nameof(CanEditActiveNote))]
    private bool _isDeleting;

    private int _deleteInProgress;
    private long _lifecycleGeneration;
    private long _saveOperationId;
    private long _activeSaveOperationId;
    private const int SavingPresentationDelayMs = 120;

    public NotesViewModel(
        NoteBook collection,
        INoteStore store,
        int autosaveDebounceMs = NoteOptions.DefaultAutosaveDebounceMs)
    {
        _collection = collection;
        _store = store;
        _autosaveDebounceMs = Math.Max(0, autosaveDebounceMs);
        _uiContext = SynchronizationContext.Current;
    }

    public ObservableCollection<NoteListItemViewModel> VisibleNotes { get; } = [];

    public int MaxNotes => _collection.MaxNotes;

    public int MaxCharactersPerNote => _collection.MaxCharactersPerNote;

    public bool IsDirty => Volatile.Read(ref _editRevision) != Volatile.Read(ref _savedRevision);

    public long ContentRevision => Volatile.Read(ref _editRevision);

    public bool HasUnsavedChanges => IsDirty || IsOverCharacterLimit;

    public bool CanCreateOrEdit => !IsLoading && !IsStorageBlocked && !IsDeleting;

    public bool CanEditActiveNote => CanCreateOrEdit && IsEditing && ActiveNoteId is not null;

    /// <summary>
    /// Host-provided clipboard write callback returning <c>true</c> only when the copy actually succeeded.
    /// </summary>
    public Func<string, bool>? CopyHandler { get; set; }

    partial void OnSearchQueryChanged(string value)
    {
        SelectedIndex = -1;
        RefreshList();
    }

    partial void OnEditorTextChanged(string value)
    {
        UpdateCharacterCount(value);

        if (_suppressContentCallback || !IsEditing || ActiveNoteId is not Guid id || Volatile.Read(ref _deleteInProgress) != 0)
        {
            return;
        }

        if (IsLoading || Volatile.Read(ref _deleteInProgress) != 0)
        {
            return;
        }

        if (IsStorageBlocked)
        {
            SetError("Storage is locked for recovery. Retry loading before editing.");
            SetSaveState(NoteSaveState.Error, "Storage error");
            return;
        }

        if (value.Length > _collection.MaxCharactersPerNote)
        {
            IsOverCharacterLimit = true;
            CancelDebounce();
            SetError($"Character limit reached ({_collection.MaxCharactersPerNote:N0} max). Trim text to save.");
            SetSaveState(NoteSaveState.Error, "Limit exceeded");
            return;
        }

        if (IsOverCharacterLimit)
        {
            IsOverCharacterLimit = false;
            ClearError();
        }

        var (updated, error) = _collection.TryUpdate(id, value, DateTimeOffset.UtcNow);
        if (updated is null)
        {
            SetError(error ?? "Unable to update note.");
            SetSaveState(NoteSaveState.Error, "Update failed");
            return;
        }

        Interlocked.Increment(ref _editRevision);
        if (!IsEditing)
        {
            RefreshList();
        }

        ScheduleDebouncedSave();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_isLoaded || _isLoadInFlight || _disposed)
        {
            return;
        }

        await LoadFromStoreAsync(cancellationToken).ConfigureAwait(true);
    }

    [RelayCommand]
    public async Task RetryLoadAsync()
    {
        if (_disposed || _isLoadInFlight)
        {
            return;
        }

        if (HasUnsavedChanges)
        {
            SetError("Cannot reload while unsaved changes exist.");
            return;
        }

        await LoadFromStoreAsync(CancellationToken.None).ConfigureAwait(true);
    }

    private async Task LoadFromStoreAsync(CancellationToken cancellationToken)
    {
        if (_isLoadInFlight)
        {
            return;
        }

        _isLoadInFlight = true;
        IsLoading = true;
        try
        {
            var result = await _store.LoadAsync(cancellationToken).ConfigureAwait(true);
            _isLoaded = true;

            if (result.WasCorrupted)
            {
                IsStorageBlocked = true;
                SetError(result.ErrorMessage ?? "Notes storage is corrupted. Original file preserved.");
                SetSaveState(NoteSaveState.Error, "Storage error");
            }
            else
            {
                IsStorageBlocked = false;
                if (!HasUnsavedChanges)
                {
                    _collection.LoadFrom(result.Notes);
                    if (SaveState == NoteSaveState.Error)
                    {
                        ClearError();
                        SetSaveState(NoteSaveState.Idle, string.Empty);
                    }
                }
            }

            RefreshList();
        }
        finally
        {
            _isLoadInFlight = false;
            IsLoading = false;
        }
    }

    public void RefreshList()
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var sorted = _collection.GetAllSorted();
        var filtered = NoteSearchService.Filter(sorted, SearchQuery);
        var selectedId = SelectedIndex >= 0 && SelectedIndex < VisibleNotes.Count
            ? VisibleNotes[SelectedIndex].Id
            : (Guid?)null;

        var hasPinnedInView = filtered.Any(static n => n.IsPinned);
        var seenPinnedHeader = false;
        var seenRecentHeader = false;

        // Index existing items by Id so we reconcile VisibleNotes in place without rebuilding WPF containers.
        var existingById = VisibleNotes.Count > 0
            ? VisibleNotes.ToDictionary(static item => item.Id)
            : null;

        var targetIds = new HashSet<Guid>(filtered.Count);
        for (var i = 0; i < filtered.Count; i++)
        {
            targetIds.Add(filtered[i].Id);
        }

        for (var i = VisibleNotes.Count - 1; i >= 0; i--)
        {
            if (!targetIds.Contains(VisibleNotes[i].Id))
            {
                VisibleNotes.RemoveAt(i);
            }
        }

        var restoredIndex = -1;
        for (var i = 0; i < filtered.Count; i++)
        {
            var note = filtered[i];
            var showHeader = false;
            var headerText = string.Empty;
            if (hasPinnedInView)
            {
                if (note.IsPinned && !seenPinnedHeader)
                {
                    showHeader = true;
                    headerText = "Pinned";
                    seenPinnedHeader = true;
                }
                else if (!note.IsPinned && !seenRecentHeader)
                {
                    showHeader = true;
                    headerText = "Recent";
                    seenRecentHeader = true;
                }
            }

            NoteListItemViewModel vm;
            if (existingById is not null && existingById.TryGetValue(note.Id, out var existing))
            {
                vm = existing;
                vm.Update(note, nowUtc, showHeader, headerText);
                var currentIndex = VisibleNotes.IndexOf(vm);
                if (currentIndex != i)
                {
                    VisibleNotes.Move(currentIndex, i);
                }
            }
            else
            {
                vm = new NoteListItemViewModel(note, nowUtc)
                {
                    ShowSectionHeader = showHeader,
                    SectionHeaderText = headerText,
                };
                VisibleNotes.Insert(i, vm);
            }

            var isSel = selectedId == vm.Id;
            vm.IsSelected = isSel;
            if (isSel)
            {
                restoredIndex = i;
            }
        }

        SelectedIndex = restoredIndex >= 0
            ? restoredIndex
            : (VisibleNotes.Count > 0 && SelectedIndex >= 0 ? Math.Min(SelectedIndex, VisibleNotes.Count - 1) : -1);
        if (SelectedIndex >= 0 && SelectedIndex < VisibleNotes.Count)
        {
            VisibleNotes[SelectedIndex].IsSelected = true;
        }

        HasNotes = sorted.Count > 0;
        IsEmpty = !HasNotes;
        HasNoSearchResults = HasNotes && filtered.Count == 0;
        FooterCountText = sorted.Count == 1 ? "1 note" : $"{sorted.Count} notes";
    }

    public void MoveSelection(int delta)
    {
        if (VisibleNotes.Count == 0)
        {
            SelectedIndex = -1;
            return;
        }

        var next = SelectedIndex < 0
            ? (delta > 0 ? 0 : VisibleNotes.Count - 1)
            : Math.Clamp(SelectedIndex + delta, 0, VisibleNotes.Count - 1);

        SetSelectedIndex(next);
    }

    public void SetSelectedIndex(int index)
    {
        for (var i = 0; i < VisibleNotes.Count; i++)
        {
            VisibleNotes[i].IsSelected = i == index;
        }

        SelectedIndex = index;
    }

    public async Task OpenSelectedNoteAsync()
    {
        if (SelectedIndex >= 0 && SelectedIndex < VisibleNotes.Count)
        {
            await OpenNoteAsync(VisibleNotes[SelectedIndex]);
        }
    }

    private bool IsOperationSuperseded(long lifecycleGen) =>
        _disposed
        || IsLoading
        || IsStorageBlocked
        || Volatile.Read(ref _deleteInProgress) != 0
        || lifecycleGen != Volatile.Read(ref _lifecycleGeneration);

    [RelayCommand]
    public async Task CreateNoteAsync()
    {
        if (IsLoading || Volatile.Read(ref _deleteInProgress) != 0 || _disposed)
        {
            return;
        }

        if (IsStorageBlocked)
        {
            SetError("Storage is locked for recovery. Retry loading before creating notes.");
            return;
        }

        if (IsOverCharacterLimit)
        {
            SetError($"Character limit reached ({_collection.MaxCharactersPerNote:N0} max). Trim text to save.");
            SetSaveState(NoteSaveState.Error, "Limit exceeded");
            return;
        }

        var gen = Volatile.Read(ref _lifecycleGeneration);
        if (!await FlushPendingSaveAsync() || IsOperationSuperseded(gen) || IsOverCharacterLimit)
        {
            // Keep the current note open and error visible rather than hiding an unresolved save failure.
            return;
        }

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
        if (item is null || IsLoading || Volatile.Read(ref _deleteInProgress) != 0 || _disposed)
        {
            return;
        }

        var gen = Volatile.Read(ref _lifecycleGeneration);
        if (!await FlushPendingSaveAsync() || IsOperationSuperseded(gen) || IsOverCharacterLimit)
        {
            return;
        }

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
        if (_disposed || Volatile.Read(ref _deleteInProgress) != 0)
        {
            return;
        }

        if (IsStorageBlocked && !HasUnsavedChanges)
        {
            IsConfirmingDelete = false;
            IsEditing = false;
            ActiveNoteId = null;
            ActiveNotePinned = false;
            RefreshList();
            return;
        }

        var gen = Volatile.Read(ref _lifecycleGeneration);
        if (!await FlushPendingSaveAsync() || _disposed || Volatile.Read(ref _deleteInProgress) != 0 || gen != Volatile.Read(ref _lifecycleGeneration))
        {
            return;
        }

        IsConfirmingDelete = false;
        IsEditing = false;
        ActiveNoteId = null;
        ActiveNotePinned = false;
        RefreshList();
    }

    [RelayCommand]
    public async Task<bool> SaveNowAsync()
    {
        CancelDebounce();
        return await FlushPendingSaveAsync();
    }

    [RelayCommand]
    public Task<bool> RetrySaveAsync() => SaveNowAsync();

    [RelayCommand]
    private void ClearSearch() => SearchQuery = string.Empty;

    [RelayCommand]
    private async Task TogglePinActiveNoteAsync()
    {
        if (ActiveNoteId is not Guid id || IsStorageBlocked || IsLoading || Volatile.Read(ref _deleteInProgress) != 0 || _disposed)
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
        if (item is null || IsStorageBlocked || IsLoading || Volatile.Read(ref _deleteInProgress) != 0 || _disposed)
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

        var copied = CopyHandler?.Invoke(EditorText) ?? false;
        ShowFeedback(copied ? "Copied" : "Copy failed");
    }

    [RelayCommand]
    private void RequestDelete()
    {
        if (ActiveNoteId is null || IsStorageBlocked)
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
        if (ActiveNoteId is not Guid id || IsStorageBlocked || Volatile.Read(ref _deleteInProgress) != 0)
        {
            IsConfirmingDelete = false;
            return;
        }

        var gen = Volatile.Read(ref _lifecycleGeneration);
        CancelDebounce();
        _lastDeletedNote = _collection.GetById(id);
        _collection.Delete(id);
        Interlocked.Increment(ref _editRevision);
        RefreshList();

        var saved = await FlushPendingSaveAsync();
        if (_disposed || Volatile.Read(ref _deleteInProgress) != 0 || gen != Volatile.Read(ref _lifecycleGeneration))
        {
            IsConfirmingDelete = false;
            return;
        }

        if (!saved)
        {
            if (_lastDeletedNote is not null)
            {
                _collection.Restore(_lastDeletedNote);
                _lastDeletedNote = null;
                RefreshList();
            }

            IsConfirmingDelete = false;
            return;
        }

        CanUndoDelete = _lastDeletedNote is not null;
        IsConfirmingDelete = false;
        IsEditing = false;
        ActiveNoteId = null;
        ActiveNotePinned = false;
        _suppressContentCallback = true;
        EditorText = string.Empty;
        _suppressContentCallback = false;
        ShowFeedback("Note deleted");
    }

    [RelayCommand]
    private async Task UndoDeleteAsync()
    {
        if (_lastDeletedNote is null || IsStorageBlocked || IsLoading || Volatile.Read(ref _deleteInProgress) != 0 || _disposed)
        {
            return;
        }

        var gen = Volatile.Read(ref _lifecycleGeneration);
        var note = _lastDeletedNote;
        _collection.Restore(note);
        Interlocked.Increment(ref _editRevision);
        RefreshList();

        if (await FlushPendingSaveAsync() && gen == Volatile.Read(ref _lifecycleGeneration) && Volatile.Read(ref _deleteInProgress) == 0)
        {
            _lastDeletedNote = null;
            CanUndoDelete = false;
            ShowFeedback("Note restored");
        }
        else if (gen == Volatile.Read(ref _lifecycleGeneration) && Volatile.Read(ref _deleteInProgress) == 0)
        {
            _collection.Delete(note.Id);
            RefreshList();
        }
    }

    /// <summary>
    /// Flushes any dirty note changes to persistent storage without cancelling an active save.
    /// Returns <c>true</c> only when all current edits are safely persisted (or nothing is dirty).
    /// </summary>
    public Task<bool> FlushPendingSaveAsync(CancellationToken cancellationToken = default)
    {
        CancelDebounce();
        return FlushCoreAsync(cancellationToken);
    }

    private async Task<bool> FlushCoreAsync(CancellationToken cancellationToken)
    {
        if (_disposed || Volatile.Read(ref _deleteInProgress) != 0)
        {
            return !IsDirty;
        }

        if (IsStorageBlocked || IsLoading)
        {
            return false;
        }

        if (IsOverCharacterLimit)
        {
            PostToUi(() =>
            {
                SetError($"Character limit reached ({_collection.MaxCharactersPerNote:N0} max). Trim text to save.");
                SetSaveState(NoteSaveState.Error, "Limit exceeded");
            });
            return false;
        }

        if (!IsDirty)
        {
            return true;
        }

        var gen = Volatile.Read(ref _lifecycleGeneration);
        await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            while (!_disposed && !IsStorageBlocked && Volatile.Read(ref _deleteInProgress) == 0 && gen == Volatile.Read(ref _lifecycleGeneration))
            {
                if (IsOverCharacterLimit)
                {
                    return false;
                }

                var targetRevision = Volatile.Read(ref _editRevision);
                if (targetRevision == Volatile.Read(ref _savedRevision))
                {
                    return !IsOverCharacterLimit;
                }

                var saveOpId = Interlocked.Increment(ref _saveOperationId);
                Volatile.Write(ref _activeSaveOperationId, saveOpId);

                using var savingIndicatorCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
                var indicatorToken = savingIndicatorCts.Token;
                _ = Task.Delay(SavingPresentationDelayMs, indicatorToken).ContinueWith(
                    t =>
                    {
                        if (t.IsCanceled
                            || indicatorToken.IsCancellationRequested
                            || Volatile.Read(ref _activeSaveOperationId) != saveOpId
                            || _disposed
                            || IsStorageBlocked
                            || IsOverCharacterLimit
                            || Volatile.Read(ref _deleteInProgress) != 0
                            || gen != Volatile.Read(ref _lifecycleGeneration))
                        {
                            return;
                        }

                        PostToUi(() =>
                        {
                            if (indicatorToken.IsCancellationRequested
                                || Volatile.Read(ref _activeSaveOperationId) != saveOpId
                                || _disposed
                                || IsStorageBlocked
                                || IsOverCharacterLimit
                                || Volatile.Read(ref _deleteInProgress) != 0
                                || gen != Volatile.Read(ref _lifecycleGeneration)
                                || Volatile.Read(ref _editRevision) != targetRevision
                                || Volatile.Read(ref _savedRevision) >= targetRevision
                                || SaveState == NoteSaveState.Error)
                            {
                                return;
                            }

                            SetSaveState(NoteSaveState.Saving, "Saving…");
                        });
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.NotOnFaulted,
                    TaskScheduler.Default);

                var snapshot = _collection.GetAllSorted();
                try
                {
                    await _store.SaveAsync(snapshot, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.CompareExchange(ref _activeSaveOperationId, 0, saveOpId);
                    savingIndicatorCts.Cancel();
                }

                if (_disposed || Volatile.Read(ref _deleteInProgress) != 0 || gen != Volatile.Read(ref _lifecycleGeneration))
                {
                    return false;
                }

                Volatile.Write(ref _savedRevision, targetRevision);

                if (IsOverCharacterLimit)
                {
                    // An older in-flight save must never clear a newer validation error.
                    return false;
                }

                if (Volatile.Read(ref _editRevision) == targetRevision)
                {
                    PostToUi(() =>
                    {
                        // Recheck freshness on the UI thread in case a newer edit or limit error arrived while queued.
                        if (_disposed
                            || IsOverCharacterLimit
                            || Volatile.Read(ref _deleteInProgress) != 0
                            || Volatile.Read(ref _editRevision) != targetRevision
                            || Volatile.Read(ref _savedRevision) < targetRevision
                            || gen != Volatile.Read(ref _lifecycleGeneration))
                        {
                            return;
                        }

                        ClearError();
                        SetSaveState(NoteSaveState.Saved, "Saved");
                    });
                    return true;
                }
            }

            return !HasUnsavedChanges;
        }
        catch (OperationCanceledException)
        {
            return !IsDirty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (gen == Volatile.Read(ref _lifecycleGeneration) && Volatile.Read(ref _deleteInProgress) == 0 && !_disposed)
            {
                PostToUi(() =>
                {
                    if (_disposed
                        || gen != Volatile.Read(ref _lifecycleGeneration)
                        || Volatile.Read(ref _deleteInProgress) != 0
                        || (!IsDirty && !IsStorageBlocked))
                    {
                        return;
                    }

                    SetError("Could not save notes locally.");
                    SetSaveState(NoteSaveState.Error, "Save failed");
                });
            }

            return false;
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

    private void PostToUi(Action action)
    {
        if (_uiContext is not null)
        {
            if (SynchronizationContext.Current == _uiContext)
            {
                action();
            }
            else
            {
                _uiContext.Post(_ => action(), null);
            }

            return;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            if (dispatcher.CheckAccess())
            {
                action();
            }
            else
            {
                dispatcher.BeginInvoke(action);
            }

            return;
        }

        action();
    }

    private Task PostToUiAsync(Action action)
    {
        if (_uiContext is not null)
        {
            if (SynchronizationContext.Current == _uiContext)
            {
                action();
                return Task.CompletedTask;
            }

            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _uiContext.Post(_ =>
            {
                try
                {
                    action();
                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }, null);
            return tcs.Task;
        }

        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is not null && !dispatcher.HasShutdownStarted && !dispatcher.HasShutdownFinished)
        {
            if (dispatcher.CheckAccess())
            {
                action();
                return Task.CompletedTask;
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        action();
        return Task.CompletedTask;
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
        if (!IsStorageBlocked && !IsDirty && SaveState != NoteSaveState.Error)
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
        if (IsStorageBlocked || _disposed)
        {
            return;
        }

        // Keep NoteSaveState.Saving for callers while avoiding flashing "Saving…" on every keystroke.
        SetSaveState(NoteSaveState.Saving, "Unsaved changes");
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        _debounceCts = cts;
        var debounceToken = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                if (_autosaveDebounceMs > 0)
                {
                    await Task.Delay(_autosaveDebounceMs, debounceToken).ConfigureAwait(false);
                }

                if (debounceToken.IsCancellationRequested)
                {
                    return;
                }

                // Never pass debounceToken into FlushCoreAsync — a new keystroke must not kill an in-flight save.
                await FlushCoreAsync(_disposeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Superseded by a newer keystroke, explicit save, or disposal.
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Returns an ordered snapshot of all notes currently held in memory.
    /// </summary>
    public IReadOnlyList<Note> GetNotesSnapshot()
    {
        return _collection.GetAllSorted();
    }

    /// <summary>
    /// Cancels pending autosaves, acquires the save gate, deletes persisted files first,
    /// and clears in-memory notes only after primary storage deletion succeeds.
    /// </summary>
    public async Task<DataManagementResult> DeleteAllNotesAsync(
        Func<Task<(bool Ok, bool PrimaryDeleted, IReadOnlyList<string> Failed)>>? deleteFilesAsync = null,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return DataManagementResult.Fail("Notes view model is disposed.");
        }

        if (IsLoading || !_isLoaded)
        {
            return DataManagementResult.Fail("Quick Notes are still loading. Wait for loading to complete before deleting.");
        }

        if (Interlocked.CompareExchange(ref _deleteInProgress, 1, 0) != 0)
        {
            return DataManagementResult.Fail("Quick Notes deletion is already in progress.");
        }

        var previousSaveState = SaveState;
        var previousSaveStatusText = SaveStatusText;
        PostToUi(() =>
        {
            IsDeleting = true;
            SetSaveState(NoteSaveState.Saving, "Deleting…");
        });
        CancelDebounce();

        var acquired = false;
        var deleteSucceeded = false;
        try
        {
            await _saveGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            acquired = true;

            cancellationToken.ThrowIfCancellationRequested();

            var allOk = true;
            IReadOnlyList<string> failed = [];

            if (deleteFilesAsync is not null)
            {
                var result = await deleteFilesAsync().ConfigureAwait(false);
                allOk = result.Ok;
                failed = result.Failed;

                // If the primary store could not be deleted, preserve all in-memory notes and drafts.
                if (!result.PrimaryDeleted)
                {
                    return DataManagementResult.Fail(
                        "Could not delete Quick Notes storage. Your notes and drafts were preserved in memory.",
                        partial: false,
                        failedItems: failed);
                }
            }
            else
            {
                await _store.SaveAsync([], cancellationToken).ConfigureAwait(false);
            }

            _collection.LoadFrom([]);
            _lastDeletedNote = null;
            Interlocked.Increment(ref _lifecycleGeneration);

            var rev = Interlocked.Increment(ref _editRevision);
            Volatile.Write(ref _savedRevision, rev);
            deleteSucceeded = true;

            await PostToUiAsync(() =>
            {
                if (_disposed)
                {
                    return;
                }

                CanUndoDelete = false;
                IsConfirmingDelete = false;
                IsEditing = false;
                ActiveNoteId = null;
                ActiveNotePinned = false;
                SelectedIndex = -1;
                _suppressContentCallback = true;
                EditorText = string.Empty;
                _suppressContentCallback = false;
                UpdateCharacterCount(string.Empty);
                IsOverCharacterLimit = false;
                IsStorageBlocked = false;
                SearchQuery = string.Empty;
                ClearError();
                ClearFeedback();
                SetSaveState(NoteSaveState.Idle, string.Empty);
                RefreshList();
            }).ConfigureAwait(false);

            if (!allOk)
            {
                return DataManagementResult.Fail(
                    "Quick Notes were deleted, but some backup files could not be removed.",
                    partial: true,
                    failedItems: failed);
            }

            return DataManagementResult.Ok("All Quick Notes have been deleted.");
        }
        catch (OperationCanceledException)
        {
            return DataManagementResult.Cancelled("Quick Notes deletion was cancelled. Your notes were preserved.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return DataManagementResult.Fail("Could not delete Quick Notes storage cleanly. Your notes were preserved.");
        }
        finally
        {
            if (acquired)
            {
                _saveGate.Release();
            }

            Interlocked.Exchange(ref _deleteInProgress, 0);
            await PostToUiAsync(() =>
            {
                IsDeleting = false;
                if (deleteSucceeded || _disposed)
                {
                    return;
                }

                // Restore save state and resume pending autosave only after deletion coordination has completed.
                if (IsStorageBlocked || IsOverCharacterLimit || previousSaveState == NoteSaveState.Error)
                {
                    SetSaveState(previousSaveState, previousSaveStatusText);
                }
                else if (IsDirty)
                {
                    ScheduleDebouncedSave();
                }
                else if (previousSaveState == NoteSaveState.Saving)
                {
                    var hasContent = HasNotes || IsEditing;
                    SetSaveState(hasContent ? NoteSaveState.Saved : NoteSaveState.Idle, hasContent ? "Saved" : string.Empty);
                }
                else
                {
                    SetSaveState(previousSaveState, previousSaveStatusText);
                }
            }).ConfigureAwait(false);
        }
    }

    private void CancelDebounce()
    {
        var cts = Interlocked.Exchange(ref _debounceCts, null);
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            finally
            {
                cts.Dispose();
            }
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
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        // Do not dispose _saveGate while an async save/delete might still hold it; GC reclaims WaitHandle-free SemaphoreSlim.
    }
}
