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
