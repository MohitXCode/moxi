using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Notes;
using Moxi.Platform.Windows.Notes;
using Xunit;

namespace Moxi.IntegrationTests;

public sealed class NotesViewModelAndStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _notesPath;

    public NotesViewModelAndStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "MoxiNotesTests", Guid.NewGuid().ToString("N"));
        _notesPath = Path.Combine(_tempDir, "notes", "notes.dat");
    }

    [Fact]
    public async Task WindowsNoteStore_DpapiRoundTrip_PersistsAcrossSimulatedRestarts()
    {
        using (var store1 = new WindowsNoteStore(_notesPath))
        {
            var notes = new[]
            {
                new Note(Guid.NewGuid(), "First note\nSecret local content 日本語", true, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
                new Note(Guid.NewGuid(), "Second note", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
            };
            await store1.SaveAsync(notes);

            // Stored bytes must not contain plaintext note content.
            var raw = await File.ReadAllBytesAsync(_notesPath);
            var rawAscii = System.Text.Encoding.UTF8.GetString(raw);
            Assert.DoesNotContain("Secret local content", rawAscii, StringComparison.Ordinal);
        }

        using (var store2 = new WindowsNoteStore(_notesPath))
        {
            var loaded = await store2.LoadAsync();
            Assert.False(loaded.WasCorrupted);
            Assert.Equal(2, loaded.Notes.Count);
            Assert.Contains(loaded.Notes, n => n.Content.Contains("日本語", StringComparison.Ordinal) && n.IsPinned);
        }
    }

    [Fact]
    public async Task WindowsNoteStore_CorruptedFile_PreservesBackupAndNeverOverwritesSilently()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_notesPath)!);
        await File.WriteAllBytesAsync(_notesPath, [0xDE, 0xAD, 0xBE, 0xEF, 0x01, 0x02]);

        using var store = new WindowsNoteStore(_notesPath);
        var loaded = await store.LoadAsync();

        Assert.True(loaded.WasCorrupted);
        Assert.Empty(loaded.Notes);
        Assert.NotNull(loaded.BackupPath);
        Assert.True(File.Exists(loaded.BackupPath));
        Assert.True(File.Exists(_notesPath));
    }

    [Fact]
    public async Task WindowsNoteStore_EncryptionFailure_NeverFallsBackToPlaintext()
    {
        using var store = new WindowsNoteStore(_notesPath, new FailingProtector());
        var note = new Note(Guid.NewGuid(), "Top secret", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync([note]));
        Assert.False(File.Exists(_notesPath));
    }

    [Fact]
    public async Task NotesViewModel_AutosaveDebounce_RapidSwitching_AndCorruptedStorageBlock()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 40);
        await vm.InitializeAsync();

        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Note 1\nFirst body";
        Assert.Equal(NoteSaveState.Saving, vm.SaveState);

        // Rapidly create and switch to a second note; first note must flush before switching.
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Note 2\nSecond body";
        await vm.SaveNowAsync();

        Assert.Equal(NoteSaveState.Saved, vm.SaveState);
        Assert.Equal(2, store.SavedNotes.Count);
        Assert.Contains(store.SavedNotes, n => n.Title == "Note 1");
        Assert.Contains(store.SavedNotes, n => n.Title == "Note 2");

        // Corrupted store must prevent overwriting existing data.
        var corruptedStore = new InMemoryNoteStore { ReturnCorrupted = true };
        using var vmCorrupt = new NotesViewModel(new NoteBook(), corruptedStore, autosaveDebounceMs: 20);
        await vmCorrupt.InitializeAsync();
        Assert.True(vmCorrupt.HasError);
        await vmCorrupt.CreateNoteCommand.ExecuteAsync(null);
        await vmCorrupt.SaveNowAsync();
        Assert.Equal(0, corruptedStore.SaveCount);
    }

    [Fact]
    public async Task NotesViewModel_SaveFailure_ShowsErrorAndDoesNotClaimSaved()
    {
        var store = new InMemoryNoteStore { FailOnSave = true };
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Unsaved draft";
        await vm.SaveNowAsync();

        Assert.Equal(NoteSaveState.Error, vm.SaveState);
        Assert.True(vm.HasError);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task NotesViewModel_DeleteAndUndo_RestoresNote()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Keep me\nImportant details";
        await vm.SaveNowAsync();

        vm.RequestDeleteCommand.Execute(null);
        Assert.True(vm.IsConfirmingDelete);
        await vm.ConfirmDeleteCommand.ExecuteAsync(null);
        Assert.True(vm.IsEmpty);
        Assert.True(vm.CanUndoDelete);

        await vm.UndoDeleteCommand.ExecuteAsync(null);
        Assert.Single(vm.VisibleNotes);
        Assert.Equal("Keep me", vm.VisibleNotes[0].Title);
    }

    [Fact]
    public async Task NotesViewModel_RealDebouncedAutosave_PersistsWithoutExplicitSave_AndRestoresOnRestart()
    {
        var savedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (var realStore = new WindowsNoteStore(_notesPath))
        {
            var notifyingStore = new NotifyingNoteStore(realStore, () => savedSignal.TrySetResult());
            using var vm = new NotesViewModel(new NoteBook(), notifyingStore, autosaveDebounceMs: 60);
            await vm.InitializeAsync();
            await vm.CreateNoteCommand.ExecuteAsync(null);
            vm.EditorText = "Autosave proof\nPersisted without SaveNowAsync!";

            // Wait ONLY for the real debounced autosave — never call SaveNowAsync or FlushPendingSaveAsync.
            var completed = await Task.WhenAny(savedSignal.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.Same(savedSignal.Task, completed);

            // Allow final revision write and UI state update on the synchronization context.
            var deadline = DateTime.UtcNow.AddSeconds(3);
            while ((vm.IsDirty || vm.SaveState != NoteSaveState.Saved) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(15);
            }

            Assert.False(vm.IsDirty);
            Assert.Equal(NoteSaveState.Saved, vm.SaveState);
        }

        // Simulate app restart with a brand new store & view model reading from disk.
        using (var restartedStore = new WindowsNoteStore(_notesPath))
        using (var restartedVm = new NotesViewModel(new NoteBook(), restartedStore))
        {
            await restartedVm.InitializeAsync();
            Assert.Single(restartedVm.VisibleNotes);
            Assert.Equal("Autosave proof", restartedVm.VisibleNotes[0].Title);
            Assert.Equal("Autosave proof\nPersisted without SaveNowAsync!", restartedVm.VisibleNotes[0].Note.Content);
        }
    }

    [Fact]
    public async Task NotesViewModel_SaveFailureBlocksNavigationAndRetryPersists()
    {
        var store = new InMemoryNoteStore { FailOnSave = true };
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Unsaved edit\nMust not be lost";

        var saved = await vm.SaveNowAsync();
        Assert.False(saved);
        Assert.Equal(NoteSaveState.Error, vm.SaveState);
        Assert.True(vm.IsEditing);

        // Navigation commands must NOT discard/hide an unresolved save failure.
        await vm.BackToListCommand.ExecuteAsync(null);
        Assert.True(vm.IsEditing);
        Assert.True(vm.HasError);

        await vm.CreateNoteCommand.ExecuteAsync(null);
        Assert.Single(vm.VisibleNotes);

        // Retry after resolving disk failure succeeds cleanly.
        store.FailOnSave = false;
        Assert.True(await vm.SaveNowAsync());
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);
        Assert.False(vm.HasError);
        await vm.BackToListCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditing);
    }

    [Fact]
    public async Task NotesViewModel_CopyFeedbackReflectsActualClipboardResult()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Note to copy";

        vm.CopyHandler = _ => false;
        vm.CopyActiveNoteCommand.Execute(null);
        Assert.Equal("Copy failed", vm.FeedbackText);

        vm.CopyHandler = _ => true;
        vm.CopyActiveNoteCommand.Execute(null);
        Assert.Equal("Copied", vm.FeedbackText);
    }

    [Fact]
    public async Task NotesViewModel_CorruptedStorageBlocksCreateAndAllowsRetryRecovery()
    {
        var store = new InMemoryNoteStore { ReturnCorrupted = true };
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        await vm.InitializeAsync();

        Assert.True(vm.IsStorageBlocked);
        await vm.CreateNoteCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditing);
        Assert.Equal(0, store.SaveCount);

        store.ReturnCorrupted = false;
        await vm.RetryLoadAsync();
        Assert.False(vm.IsStorageBlocked);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task NotesViewModel_KeyboardSelectionMovesClampedAndPersistsLatestEditDuringSave()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var store = new BlockingNoteStore(entered, release);
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();

        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "First draft";
        var save1 = vm.SaveNowAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));

        // Edit while save #1 is actively writing.
        vm.EditorText = "Second draft";
        release.Set();
        Assert.True(await save1);

        // Second draft must be persisted (older save never overwrites newer edit).
        Assert.Contains(store.LastSaved, n => n.Content == "Second draft");

        vm.MoveSelection(1);
        Assert.Equal(0, vm.SelectedIndex);
        vm.MoveSelection(1);
        Assert.Equal(0, vm.SelectedIndex);
    }

    [Fact]
    public async Task NotesViewModel_CharacterLimit_ExactSaves_OversizedBlocksNavAndRecovers()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);

        // Exactly 20,000 characters must save cleanly.
        var exact = new string('a', NoteOptions.DefaultMaxCharactersPerNote);
        vm.EditorText = exact;
        Assert.False(vm.IsOverCharacterLimit);
        Assert.True(await vm.SaveNowAsync());
        Assert.Equal(exact, store.SavedNotes[0].Content);

        // Oversized content (>20,000) keeps draft, flags unsaved, blocks navigation, and preserves last valid persisted note.
        var oversized = new string('b', NoteOptions.DefaultMaxCharactersPerNote + 25);
        vm.EditorText = oversized;
        Assert.True(vm.IsOverCharacterLimit);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(NoteSaveState.Error, vm.SaveState);
        Assert.Equal(oversized, vm.EditorText); // Never silently truncated
        Assert.False(await vm.SaveNowAsync());
        Assert.Equal(exact, store.SavedNotes[0].Content);

        await vm.BackToListCommand.ExecuteAsync(null);
        Assert.True(vm.IsEditing);
        await vm.CreateNoteCommand.ExecuteAsync(null);
        Assert.Single(vm.VisibleNotes);

        // Trimming back to valid content recovers and saves cleanly.
        var trimmed = "Recovered valid note";
        vm.EditorText = trimmed;
        Assert.False(vm.IsOverCharacterLimit);
        Assert.True(await vm.SaveNowAsync());
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);
        Assert.Equal(trimmed, store.SavedNotes[0].Content);
        Assert.False(vm.HasError);
    }

    [Fact]
    public async Task NotesViewModel_OversizedEditDuringInFlightSave_DoesNotClearValidationError()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var store = new BlockingNoteStore(entered, release);
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Valid initial draft";

        var inFlight = vm.SaveNowAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));

        vm.EditorText = new string('x', NoteOptions.DefaultMaxCharactersPerNote + 10);
        Assert.True(vm.IsOverCharacterLimit);

        release.Set();
        Assert.False(await inFlight);
        Assert.True(vm.IsOverCharacterLimit);
        Assert.Equal(NoteSaveState.Error, vm.SaveState);
        Assert.True(vm.HasError);
    }

    [Fact]
    public async Task NotesViewModel_DelayedInitialLoad_BlocksCreateAndOverlappingInit_AndRetryRefusesDirtyOverwrite()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var loadCalls = 0;
        var store = new DelayedLoadNoteStore(() =>
        {
            Interlocked.Increment(ref loadCalls);
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(2));
            return new NoteLoadResult([]);
        });

        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        var init1 = vm.InitializeAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(vm.IsLoading);
        Assert.False(vm.CanCreateOrEdit);

        // Overlapping init and create must be ignored while loading.
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditing);

        release.Set();
        await init1;
        Assert.False(vm.IsLoading);
        Assert.True(vm.CanCreateOrEdit);
        Assert.Equal(1, loadCalls);

        // RetryLoadAsync must refuse to overwrite unsaved changes.
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Unsaved local edit";
        await vm.RetryLoadAsync();
        Assert.Equal(1, loadCalls);
        Assert.True(vm.HasError);
        Assert.Equal("Unsaved local edit", vm.EditorText);
    }

    private sealed class DelayedLoadNoteStore(Func<NoteLoadResult> load) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.Run(load, cancellationToken);

        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class NotifyingNoteStore(INoteStore inner, Action onSaved) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            inner.LoadAsync(cancellationToken);

        public async Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default)
        {
            await inner.SaveAsync(notes, cancellationToken);
            onSaved();
        }
    }

    private sealed class BlockingNoteStore(ManualResetEventSlim entered, ManualResetEventSlim release) : INoteStore
    {
        private bool _blockedOnce;

        public IReadOnlyList<Note> LastSaved { get; private set; } = [];

        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new NoteLoadResult([]));

        public async Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default)
        {
            if (!_blockedOnce)
            {
                _blockedOnce = true;
                await Task.Run(() =>
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(2), cancellationToken);
                }, cancellationToken);
            }

            LastSaved = [.. notes];
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class FailingProtector : INoteProtector
    {
        public byte[] Protect(byte[] plaintext) => throw new InvalidOperationException("Simulated encryption failure");

        public byte[] Unprotect(byte[] ciphertext) => throw new InvalidOperationException("Simulated decryption failure");
    }

    private sealed class InMemoryNoteStore : INoteStore
    {
        public List<Note> SavedNotes { get; private set; } = [];

        public int SaveCount { get; private set; }

        public bool ReturnCorrupted { get; set; }

        public bool FailOnSave { get; set; }

        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(ReturnCorrupted
                ? new NoteLoadResult([], WasCorrupted: true, ErrorMessage: "Corrupted preview store")
                : new NoteLoadResult(SavedNotes.ToArray()));

        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default)
        {
            if (FailOnSave)
            {
                throw new IOException("Simulated disk-full failure");
            }

            SaveCount++;
            SavedNotes = [.. notes];
            return Task.CompletedTask;
        }
    }
}
