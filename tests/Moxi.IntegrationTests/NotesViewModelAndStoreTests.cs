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

    [Fact]
    public async Task NotesViewModel_InPlaceReconciliation_PinnedRecentHeaders_AndClearSearch()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        await vm.InitializeAsync();

        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Pinned note\nImportant";
        await vm.TogglePinActiveNoteCommand.ExecuteAsync(null);
        await vm.BackToListCommand.ExecuteAsync(null);

        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Recent note\nDetails";
        await vm.SaveNowAsync();
        await vm.BackToListCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.VisibleNotes.Count);
        Assert.True(vm.VisibleNotes[0].ShowSectionHeader);
        Assert.Equal("Pinned", vm.VisibleNotes[0].SectionHeaderText);
        Assert.True(vm.VisibleNotes[1].ShowSectionHeader);
        Assert.Equal("Recent", vm.VisibleNotes[1].SectionHeaderText);

        var pinnedItemRef = vm.VisibleNotes[0];
        var recentItemRef = vm.VisibleNotes[1];

        vm.SearchQuery = "Pinned";
        var filteredItem = Assert.Single(vm.VisibleNotes);
        Assert.Same(pinnedItemRef, filteredItem);

        vm.ClearSearchCommand.Execute(null);
        Assert.Equal(2, vm.VisibleNotes.Count);
        Assert.Same(pinnedItemRef, vm.VisibleNotes[0]);
        Assert.Equal(recentItemRef.Id, vm.VisibleNotes[1].Id);

        var restoredRecent = vm.VisibleNotes[1];
        vm.RefreshList();
        Assert.Same(pinnedItemRef, vm.VisibleNotes[0]);
        Assert.Same(restoredRecent, vm.VisibleNotes[1]);
    }

    [Fact]
    public async Task NotesViewModel_InitialLoading_GuardsDuplicateInitAndNavigation()
    {
        var loadGate = new TaskCompletionSource<NoteLoadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loadCalls = 0;
        var store = new CustomLoadNoteStore(() =>
        {
            Interlocked.Increment(ref loadCalls);
            return loadGate.Task;
        });

        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        var init1 = vm.InitializeAsync();
        var init2 = vm.InitializeAsync();
        Assert.True(vm.IsLoading);
        Assert.False(vm.CanCreateOrEdit);

        await vm.CreateNoteCommand.ExecuteAsync(null);
        Assert.False(vm.IsEditing);

        loadGate.SetResult(new NoteLoadResult([new Note(Guid.NewGuid(), "Loaded note\nBody", false, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)]));
        await Task.WhenAll(init1, init2);

        Assert.Equal(1, loadCalls);
        Assert.False(vm.IsLoading);
        Assert.True(vm.CanCreateOrEdit);
        Assert.Single(vm.VisibleNotes);
    }

    [Fact]
    public async Task NotesViewModel_CharacterLimit_Boundaries_AndUnicode()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);

        // 19,999 chars
        vm.EditorText = new string('a', NoteOptions.DefaultMaxCharactersPerNote - 1);
        Assert.False(vm.IsOverCharacterLimit);
        Assert.True(await vm.SaveNowAsync());

        // 20,000 chars with Unicode
        vm.EditorText = new string('あ', NoteOptions.DefaultMaxCharactersPerNote);
        Assert.False(vm.IsOverCharacterLimit);
        Assert.True(await vm.SaveNowAsync());

        // 20,001 chars -> preserved draft, save blocked, last valid persisted preserved
        var over = new string('あ', NoteOptions.DefaultMaxCharactersPerNote + 1);
        vm.EditorText = over;
        Assert.True(vm.IsOverCharacterLimit);
        Assert.Equal("Limit exceeded", vm.SaveStatusText);
        Assert.Equal(over, vm.EditorText);
        Assert.False(await vm.SaveNowAsync());
        Assert.Equal(NoteOptions.DefaultMaxCharactersPerNote, store.SavedNotes[0].Content.Length);

        // Back below limit recovers cleanly
        vm.EditorText = "Recovered";
        Assert.False(vm.IsOverCharacterLimit);
        Assert.True(await vm.SaveNowAsync());
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public async Task NotesViewModel_SaveStatus_AvoidsFlashingSavingOnKeystroke_AndOrdersRevisions()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var store = new BlockingNoteStore(entered, release);
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);

        vm.EditorText = "Draft A";
        Assert.Equal(NoteSaveState.Saving, vm.SaveState);
        Assert.Equal("Unsaved changes", vm.SaveStatusText);

        var saveTask = vm.SaveNowAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));
        vm.EditorText = "Draft B";
        release.Set();
        Assert.True(await saveTask);
        Assert.False(vm.IsDirty);
        Assert.Equal("Saved", vm.SaveStatusText);
        Assert.Equal("Draft B", store.LastSaved[0].Content);
    }

    [Fact]
    public void NotesControl_UndoIsolation_UnloadReload_AndDataContextReplacement()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new InMemoryNoteStore();
            using var vm1 = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
            vm1.InitializeAsync().GetAwaiter().GetResult();

            var control = new Moxi.App.Controls.NotesControl { DataContext = vm1, Width = 380, Height = 260 };
            var host = new System.Windows.Window
            {
                Width = 400,
                Height = 280,
                ShowInTaskbar = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Content = control,
            };

            try
            {
                host.Show();
                host.UpdateLayout();

                // Note A: create user undo entry via TextBox.
                vm1.CreateNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                control.UpdateLayout();
                var editor = (System.Windows.Controls.TextBox)control.FindName("EditorBox");
                editor.Focus();
                editor.BeginChange();
                editor.SelectedText = "Secret Note A";
                editor.EndChange();
                Assert.True(editor.CanUndo);

                // Switch to Note B: undo stack must be cleared so Ctrl+Z cannot recover Note A.
                vm1.BackToListCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                vm1.CreateNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.False(editor.CanUndo);

                // Edit Note B then delete it -> undo stack cleared.
                editor.Focus();
                editor.BeginChange();
                editor.SelectedText = "Note B";
                editor.EndChange();
                Assert.True(editor.CanUndo);
                vm1.RequestDeleteCommand.Execute(null);
                vm1.ConfirmDeleteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.False(editor.CanUndo);

                // Unload and reload control with same DataContext -> still tracks undo isolation.
                host.Content = null;
                host.UpdateLayout();
                host.Content = control;
                host.UpdateLayout();
                vm1.CreateNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                control.UpdateLayout();
                editor.Focus();
                editor.BeginChange();
                editor.SelectedText = "Reloaded edit";
                editor.EndChange();
                Assert.True(editor.CanUndo);
                vm1.BackToListCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                Assert.False(editor.CanUndo);

                // Replace DataContext -> undo stack cleared.
                using var vm2 = new NotesViewModel(new NoteBook(), new InMemoryNoteStore(), autosaveDebounceMs: 0);
                vm2.InitializeAsync().GetAwaiter().GetResult();
                vm2.CreateNoteCommand.ExecuteAsync(null).GetAwaiter().GetResult();
                control.DataContext = vm2;
                Assert.False(editor.CanUndo);
            }
            finally
            {
                host.Close();
            }
        });
    }

    [Fact]
    public async Task DeleteAllNotesAsync_WhileEditorOpenAndConfirmingDelete_ExitsEditorClearsActiveNoteAndAllowsNewNote()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Sensitive draft\nBefore delete-all";
        await vm.TogglePinActiveNoteCommand.ExecuteAsync(null);
        vm.SearchQuery = "Sensitive";
        vm.RequestDeleteCommand.Execute(null);
        Assert.True(vm.IsEditing);
        Assert.True(vm.IsConfirmingDelete);
        Assert.NotNull(vm.ActiveNoteId);
        Assert.True(vm.CanEditActiveNote);

        var result = await vm.DeleteAllNotesAsync();
        Assert.True(result.Succeeded);
        Assert.False(vm.IsEditing);
        Assert.False(vm.IsConfirmingDelete);
        Assert.Null(vm.ActiveNoteId);
        Assert.False(vm.ActiveNotePinned);
        Assert.Equal(-1, vm.SelectedIndex);
        Assert.False(vm.CanEditActiveNote);
        Assert.True(vm.CanCreateOrEdit);
        Assert.Equal(string.Empty, vm.EditorText);
        Assert.Equal(string.Empty, vm.SearchQuery);
        Assert.False(vm.CanUndoDelete);
        Assert.Equal(NoteSaveState.Idle, vm.SaveState);
        Assert.True(vm.IsEmpty);
        Assert.Empty(store.SavedNotes);

        // Creating a fresh note after delete-all works cleanly.
        await vm.CreateNoteCommand.ExecuteAsync(null);
        Assert.True(vm.IsEditing);
        Assert.NotNull(vm.ActiveNoteId);
        Assert.True(vm.CanEditActiveNote);
    }

    [Fact]
    public async Task DeleteAllNotesAsync_DuringPendingSave_PreventsStaleSaveResurrection()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var store = new BlockingNoteStore(entered, release);
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "In-flight note";

        var saveTask = vm.SaveNowAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));

        var deleteTask = vm.DeleteAllNotesAsync(() => Task.FromResult((true, true, (IReadOnlyList<string>)[])));
        release.Set();

        await saveTask;
        var deleteResult = await deleteTask;
        Assert.True(deleteResult.Succeeded);
        Assert.False(vm.IsEditing);
        Assert.Null(vm.ActiveNoteId);
        Assert.True(vm.IsEmpty);
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public async Task DeleteAllNotesAsync_WhenPrimaryStoreFails_PreservesNotesDraftAndEditorState()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Preserved draft";
        var noteId = vm.ActiveNoteId;

        var result = await vm.DeleteAllNotesAsync(() => Task.FromResult((false, false, (IReadOnlyList<string>)["notes.dat"])));
        Assert.False(result.Succeeded);
        Assert.True(vm.IsEditing);
        Assert.Equal(noteId, vm.ActiveNoteId);
        Assert.Equal("Preserved draft", vm.EditorText);
        Assert.Single(vm.GetNotesSnapshot());
    }

    [Fact]
    public async Task NotesViewModel_SaveStatus_FastSaveSkipsSavingFlash_SlowSaveShowsSaving()
    {
        var fastStore = new InMemoryNoteStore();
        using var fastVm = new NotesViewModel(new NoteBook(), fastStore, autosaveDebounceMs: 5000);
        await fastVm.InitializeAsync();
        await fastVm.CreateNoteCommand.ExecuteAsync(null);

        var observedStatuses = new List<string>();
        fastVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NotesViewModel.SaveStatusText))
            {
                observedStatuses.Add(fastVm.SaveStatusText);
            }
        };

        fastVm.EditorText = "Fast save edit";
        Assert.True(await fastVm.SaveNowAsync());
        Assert.DoesNotContain("Saving…", observedStatuses);
        Assert.Equal("Saved", fastVm.SaveStatusText);

        var slowGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slowStore = new DelayedSaveNoteStore(() => slowGate.Task);
        using var slowVm = new NotesViewModel(new NoteBook(), slowStore, autosaveDebounceMs: 5000);
        await slowVm.InitializeAsync();
        await slowVm.CreateNoteCommand.ExecuteAsync(null);
        slowVm.EditorText = "Slow save edit";
        var slowSave = slowVm.SaveNowAsync();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (slowVm.SaveStatusText != "Saving…" && sw.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(15);
        }

        Assert.Equal("Saving…", slowVm.SaveStatusText);
        slowGate.SetResult();
        Assert.True(await slowSave);
        Assert.Equal("Saved", slowVm.SaveStatusText);
    }

    [Fact]
    public void NotesControl_SearchUndoIsolation_AndVirtualizedContainerCount()
    {
        AccessibilityTests.EnsureSharedStaDispatcher().Invoke(() =>
        {
            var store = new InMemoryNoteStore();
            var seed = Enumerable.Range(0, 100)
                .Select(i => new Note(Guid.NewGuid(), $"Note {i:000}\nBody {i}", i < 2, DateTimeOffset.UtcNow.AddMinutes(-i), DateTimeOffset.UtcNow.AddMinutes(-i)))
                .ToArray();
            store.SaveAsync(seed).GetAwaiter().GetResult();

            using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
            vm.InitializeAsync().GetAwaiter().GetResult();

            var control = new Moxi.App.Controls.NotesControl { DataContext = vm, Width = 380, Height = 260 };
            var host = new System.Windows.Window
            {
                Width = 400,
                Height = 280,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStyle = System.Windows.WindowStyle.None,
                Content = control,
            };

            try
            {
                host.Show();
                host.UpdateLayout();

                // Virtualized ListBox must realize far fewer than 100 containers.
                var listBox = (System.Windows.Controls.ListBox)control.FindName("NotesListControl");
                var realized = 0;
                for (var i = 0; i < listBox.Items.Count; i++)
                {
                    if (listBox.ItemContainerGenerator.ContainerFromIndex(i) is not null)
                    {
                        realized++;
                    }
                }
                Assert.InRange(realized, 1, 25);

                // SearchBox undo isolation across DeleteAllNotesAsync.
                var searchBox = (System.Windows.Controls.TextBox)control.FindName("SearchBox");
                searchBox.Focus();
                searchBox.BeginChange();
                searchBox.SelectedText = "secret-query";
                searchBox.EndChange();
                Assert.True(searchBox.CanUndo);

                vm.DeleteAllNotesAsync().GetAwaiter().GetResult();
                control.UpdateLayout();
                Assert.Equal(string.Empty, searchBox.Text);
                Assert.False(searchBox.CanUndo);
            }
            finally
            {
                host.Close();
            }
        });
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class DelayedSaveNoteStore(Func<Task> saveFunc) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new NoteLoadResult([]));
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => saveFunc();
    }

    private sealed class CustomLoadNoteStore(Func<Task<NoteLoadResult>> loadFunc) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) => loadFunc();
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
