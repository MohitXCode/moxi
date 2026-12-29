using System.IO;
using Moxi.App.ViewModels;
using Moxi.Core.Notes;
using Moxi.Platform.Windows.Notes;
using Xunit;

namespace Moxi.IntegrationTests;

[Collection(WpfStaTestSuite.Name)]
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

        public int SaveCount { get; private set; }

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

            SaveCount++;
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

    [Fact]
    public async Task DeleteAllNotesAsync_WhenPrimaryStoreFailsDuringPendingDebounce_PreservesDraftAndResumesAutosave()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 80);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        var noteId = vm.ActiveNoteId;

        vm.EditorText = "Draft before failed delete-all";
        Assert.True(vm.IsDirty);
        Assert.Equal("Unsaved changes", vm.SaveStatusText);
        Assert.Equal(0, store.SaveCount);

        var result = await vm.DeleteAllNotesAsync(() => Task.FromResult((false, false, (IReadOnlyList<string>)["notes.dat"])));
        Assert.False(result.Succeeded);
        Assert.True(vm.IsEditing);
        Assert.Equal(noteId, vm.ActiveNoteId);
        Assert.Equal("Draft before failed delete-all", vm.EditorText);
        Assert.Single(vm.GetNotesSnapshot());

        // Without any additional user typing, the resumed debounced autosave persists the draft.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (store.SaveCount == 0 && sw.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(20);
        }

        Assert.Equal(1, store.SaveCount);
        Assert.Single(store.SavedNotes);
        Assert.Equal("Draft before failed delete-all", store.SavedNotes[0].Content);
        Assert.False(vm.IsDirty);
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public async Task DeleteAllNotesAsync_WhenCancelledDuringPendingDebounce_PreservesDraftAndResumesAutosave()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 80);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);

        vm.EditorText = "Draft before cancelled delete-all";
        Assert.True(vm.IsDirty);
        Assert.Equal(0, store.SaveCount);

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await vm.DeleteAllNotesAsync(
            () => Task.FromResult((true, true, (IReadOnlyList<string>)[])),
            cts.Token);

        Assert.True(result.IsCancelled);
        Assert.True(vm.IsEditing);
        Assert.Equal("Draft before cancelled delete-all", vm.EditorText);

        var savedSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (vm.SaveState == NoteSaveState.Saved && store.SaveCount > 0)
        {
            savedSignal.TrySetResult();
        }
        else
        {
            vm.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(NotesViewModel.SaveState)
                    && vm.SaveState == NoteSaveState.Saved
                    && store.SaveCount > 0)
                {
                    savedSignal.TrySetResult();
                }
            };
        }

        using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await savedSignal.Task.WaitAsync(waitCts.Token);

        Assert.Equal(1, store.SaveCount);
        Assert.Single(store.SavedNotes);
        Assert.Equal("Draft before cancelled delete-all", store.SavedNotes[0].Content);
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);
    }

    [Fact]
    public async Task DeleteAllNotesAsync_WhenFailed_PreservesSaveErrorAndBlockedStorageWithoutRetryLoop()
    {
        // 1. Genuine previous save error remains visible and does not trigger an automatic retry loop.
        var failingStore = new InMemoryNoteStore { FailOnSave = true };
        using var vmError = new NotesViewModel(new NoteBook(), failingStore, autosaveDebounceMs: 30);
        await vmError.InitializeAsync();
        await vmError.CreateNoteCommand.ExecuteAsync(null);
        vmError.EditorText = "Unsaved after error";
        Assert.False(await vmError.SaveNowAsync());
        Assert.Equal(NoteSaveState.Error, vmError.SaveState);
        Assert.Equal("Save failed", vmError.SaveStatusText);

        var failDelete = await vmError.DeleteAllNotesAsync(() => Task.FromResult((false, false, (IReadOnlyList<string>)["notes.dat"])));
        Assert.False(failDelete.Succeeded);
        await Task.Delay(120);
        Assert.Equal(NoteSaveState.Error, vmError.SaveState);
        Assert.Equal("Save failed", vmError.SaveStatusText);
        Assert.Equal(0, failingStore.SaveCount);

        // 2. Blocked storage remains locked and cannot be unlocked by failed deletion.
        var corruptStore = new InMemoryNoteStore { ReturnCorrupted = true };
        using var vmBlocked = new NotesViewModel(new NoteBook(), corruptStore, autosaveDebounceMs: 30);
        await vmBlocked.InitializeAsync();
        Assert.True(vmBlocked.IsStorageBlocked);
        Assert.Equal("Storage error", vmBlocked.SaveStatusText);

        var blockedDelete = await vmBlocked.DeleteAllNotesAsync(() => Task.FromResult((false, false, (IReadOnlyList<string>)["notes.dat"])));
        Assert.False(blockedDelete.Succeeded);
        Assert.True(vmBlocked.IsStorageBlocked);
        Assert.Equal(NoteSaveState.Error, vmBlocked.SaveState);
        Assert.Equal("Storage error", vmBlocked.SaveStatusText);
        Assert.Equal(0, corruptStore.SaveCount);
    }

    [Fact]
    public async Task DelayedSavingIndicator_QueuedBeforeSaveCompletes_CannotOverwriteSavedOrErrorOrDeletedState()
    {
        var queue = new QueuedSynchronizationContext();
        static NotesViewModel CreateWithContext(INoteStore store, QueuedSynchronizationContext ctx)
        {
            var prev = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(ctx);
            try
            {
                return new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prev);
            }
        }

        // Case 1: Delayed "Saving…" is queued while SaveAsync is in flight, then executes AFTER SaveAsync completes and posts "Saved".
        var gate1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store1 = new DelayedSaveNoteStore(() => gate1.Task);
        using var vm1 = CreateWithContext(store1, queue);
        await vm1.InitializeAsync();
        await vm1.CreateNoteCommand.ExecuteAsync(null);
        vm1.EditorText = "Slow then fast finish";

        var saveTask1 = vm1.SaveNowAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (queue.PendingCount == 0 && sw.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(15);
        }

        Assert.True(queue.PendingCount >= 1);

        // Complete the underlying store write BEFORE draining the queued "Saving…" callback.
        gate1.SetResult();
        Assert.True(await saveTask1);

        queue.DrainAll();
        Assert.Equal(NoteSaveState.Saved, vm1.SaveState);
        Assert.Equal("Saved", vm1.SaveStatusText);

        // Case 2: Delayed "Saving…" is queued, then SaveAsync throws IOException ("Save failed").
        var gate2 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store2 = new DelayedSaveNoteStore(() => gate2.Task);
        using var vm2 = CreateWithContext(store2, queue);
        await vm2.InitializeAsync();
        await vm2.CreateNoteCommand.ExecuteAsync(null);
        vm2.EditorText = "Slow then fail";

        var saveTask2 = vm2.SaveNowAsync();
        sw.Restart();
        while (queue.PendingCount == 0 && sw.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(15);
        }

        Assert.True(queue.PendingCount >= 1);
        gate2.SetException(new IOException("Disk full"));
        Assert.False(await saveTask2);

        queue.DrainAll();
        Assert.Equal(NoteSaveState.Error, vm2.SaveState);
        Assert.Equal("Save failed", vm2.SaveStatusText);

        // Case 3: Delayed "Saving…" is queued, then DeleteAllNotesAsync succeeds.
        var gate3 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var store3 = new DelayedSaveNoteStore(() => gate3.Task);
        using var vm3 = CreateWithContext(store3, queue);
        await vm3.InitializeAsync();
        await vm3.CreateNoteCommand.ExecuteAsync(null);
        vm3.EditorText = "Slow then delete-all";

        var saveTask3 = vm3.SaveNowAsync();
        sw.Restart();
        while (queue.PendingCount == 0 && sw.ElapsedMilliseconds < 2000)
        {
            await Task.Delay(15);
        }

        var deleteTask3 = vm3.DeleteAllNotesAsync(() => Task.FromResult((true, true, (IReadOnlyList<string>)[])));
        // DeleteAllNotesAsync posts IsDeleting = true and awaits PostToUiAsync; drain queue as needed so delete finishes.
        while (!deleteTask3.IsCompleted)
        {
            queue.DrainAll();
            if (!gate3.Task.IsCompleted)
            {
                gate3.SetResult();
            }

            await Task.Delay(10);
        }

        await saveTask3;
        var delRes3 = await deleteTask3;
        Assert.True(delRes3.Succeeded);

        queue.DrainAll();
        Assert.Equal(NoteSaveState.Idle, vm3.SaveState);
        Assert.Equal(string.Empty, vm3.SaveStatusText);
        Assert.True(vm3.IsEmpty);
    }

    [Fact]
    public async Task ProductionDefaultDebounce_CoalescesWritingBursts_AndPersistsNewerDraftDuringDelayedSave()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store); // Uses actual 500ms default debounce
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);

        // Burst 1: 5 consecutive edits separated by < 500ms (100ms each) -> 0 premature saves during burst.
        for (var i = 1; i <= 5; i++)
        {
            vm.EditorText = $"Burst 1 step {i}";
            Assert.Equal(0, store.SaveCount);
            if (i < 5)
            {
                await Task.Delay(100);
            }
        }

        // Wait for the 500ms coalesced autosave to complete.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (store.SaveCount < 1 && sw.ElapsedMilliseconds < 2500)
        {
            await Task.Delay(25);
        }

        Assert.Equal(1, store.SaveCount);
        Assert.Equal("Burst 1 step 5", store.SavedNotes[0].Content);
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);

        // Burst 2: 3 edits separated by 100ms -> 1 more coalesced save (total 2).
        for (var i = 1; i <= 3; i++)
        {
            vm.EditorText = $"Burst 2 step {i}";
            if (i < 3)
            {
                await Task.Delay(100);
            }
        }

        sw.Restart();
        while (store.SaveCount < 2 && sw.ElapsedMilliseconds < 2500)
        {
            await Task.Delay(25);
        }

        Assert.Equal(2, store.SaveCount);
        Assert.Equal("Burst 2 step 3", store.SavedNotes[0].Content);
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);

        // Delayed save overlapping with a newer draft must persist the newer draft too.
        var inFlightEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSave = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlapSaveCount = 0;
        IReadOnlyList<Note> overlapLastSaved = [];
        var overlapStore = new DelayedSaveWithCaptureStore(async notes =>
        {
            var count = Interlocked.Increment(ref overlapSaveCount);
            if (count == 1)
            {
                inFlightEntered.TrySetResult();
                await releaseFirstSave.Task.ConfigureAwait(false);
            }

            overlapLastSaved = [.. notes];
        });
        using var overlapVm = new NotesViewModel(new NoteBook(), overlapStore);
        await overlapVm.InitializeAsync();
        await overlapVm.CreateNoteCommand.ExecuteAsync(null);

        overlapVm.EditorText = "Initial draft";
        await inFlightEntered.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Enter a newer draft while the first save is still blocked inside SaveAsync.
        overlapVm.EditorText = "Newer draft during delayed save";
        releaseFirstSave.SetResult();

        sw.Restart();
        while ((overlapVm.SaveState != NoteSaveState.Saved || overlapLastSaved.Count == 0 || overlapLastSaved[0].Content != "Newer draft during delayed save")
            && sw.ElapsedMilliseconds < 5000)
        {
            await Task.Delay(25);
        }

        Assert.Equal(NoteSaveState.Saved, overlapVm.SaveState);
        Assert.Equal("Newer draft during delayed save", overlapLastSaved.Single().Content);
        Assert.Equal(2, overlapSaveCount);
    }

    [Fact]
    public async Task DeleteAllNotesAsync_CleanNoteWithInFlightSave_DoesNotRestoreStaleSavingStatus()
    {
        var entered = new ManualResetEventSlim(false);
        var release = new ManualResetEventSlim(false);
        var store = new BlockingNoteStore(entered, release);
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 5000);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = "Clean after save";

        var saveTask = vm.SaveNowAsync();
        Assert.True(entered.Wait(TimeSpan.FromSeconds(2)));

        // Complete the save and wait for it to finish cleanly, then simulate a failed delete while clean.
        release.Set();
        Assert.True(await saveTask);
        Assert.False(vm.IsDirty);

        var failDelete = await vm.DeleteAllNotesAsync(() => Task.FromResult((false, false, (IReadOnlyList<string>)["notes.dat"])));
        Assert.False(failDelete.Succeeded);
        Assert.Equal(NoteSaveState.Saved, vm.SaveState);
        Assert.Equal("Saved", vm.SaveStatusText);
    }

    [Fact]
    public async Task DeleteAllNotesAsync_WhenPrimaryStoreFailsOnOversizedDraft_PreservesLimitErrorWithoutAutosave()
    {
        var store = new InMemoryNoteStore();
        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 30);
        await vm.InitializeAsync();
        await vm.CreateNoteCommand.ExecuteAsync(null);
        vm.EditorText = new string('x', vm.MaxCharactersPerNote + 1);
        Assert.True(vm.IsOverCharacterLimit);
        Assert.Equal(NoteSaveState.Error, vm.SaveState);
        Assert.Equal("Limit exceeded", vm.SaveStatusText);

        var failDelete = await vm.DeleteAllNotesAsync(() => Task.FromResult((false, false, (IReadOnlyList<string>)["notes.dat"])));
        Assert.False(failDelete.Succeeded);
        await Task.Delay(100);
        Assert.True(vm.IsOverCharacterLimit);
        Assert.Equal(NoteSaveState.Error, vm.SaveState);
        Assert.Equal("Limit exceeded", vm.SaveStatusText);
        Assert.Equal(0, store.SaveCount);
    }

    [Fact]
    public async Task SearchAndOrdering_IndependentSyntheticFixture_MatchesPredeterminedNoteIds()
    {
        var idPinnedAlpha = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var idPinnedBeta = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var idRecentNew = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var idRecentOld = Guid.Parse("44444444-4444-4444-4444-444444444444");
        var idUnmatched = Guid.Parse("55555555-5555-5555-5555-555555555555");

        var baseTime = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        var store = new InMemoryNoteStore();
        await store.SaveAsync(
        [
            new Note(idUnmatched, "Groceries\nMilk and bread", false, baseTime, baseTime.AddMinutes(10)),
            new Note(idRecentOld, "Budget plan\nalpha review", false, baseTime, baseTime.AddMinutes(1)),
            new Note(idPinnedBeta, "Pinned beta\nalpha checklist", true, baseTime, baseTime.AddMinutes(2)),
            new Note(idRecentNew, "Release alpha\nnotes", false, baseTime, baseTime.AddMinutes(5)),
            new Note(idPinnedAlpha, "Pinned alpha\ntop priority", true, baseTime, baseTime.AddMinutes(8)),
        ]);

        using var vm = new NotesViewModel(new NoteBook(), store, autosaveDebounceMs: 0);
        await vm.InitializeAsync();

        // All notes ordered: Pinned (newest first), then Recent (newest first).
        Assert.Equal(
            [idPinnedAlpha, idPinnedBeta, idUnmatched, idRecentNew, idRecentOld],
            vm.VisibleNotes.Select(n => n.Id).ToArray());

        // Search "alpha" must match predetermined IDs in exact pinned-then-recency order.
        vm.SearchQuery = "alpha";
        Assert.Equal(
            [idPinnedAlpha, idPinnedBeta, idRecentNew, idRecentOld],
            vm.VisibleNotes.Select(n => n.Id).ToArray());

        // Search "checklist" matches only body of idPinnedBeta.
        vm.SearchQuery = "checklist";
        Assert.Equal([idPinnedBeta], vm.VisibleNotes.Select(n => n.Id).ToArray());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public int PendingCount => _queue.Count;

        public override void Post(SendOrPostCallback d, object? state) => _queue.Enqueue((d, state));

        public void DrainAll()
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }
    }

    private sealed class DelayedSaveWithCaptureStore(Func<IReadOnlyList<Note>, Task> saveFunc) : INoteStore
    {
        public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new NoteLoadResult([]));
        public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default) => saveFunc(notes);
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
