#if DEBUG
using Moxi.App.ViewModels;
using Moxi.Core.Notes;

namespace Moxi.App.Preview;

/// <summary>
/// Isolated Debug-only in-memory note store using strictly synthetic data.
/// Compiled out of Release builds so no preview content ever ships in production.
/// </summary>
public sealed class PreviewNoteStore : INoteStore
{
    private List<Note> _notes = [];

    public bool FailOnSave { get; set; }

    public bool ReturnCorrupted { get; set; }

    public Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(ReturnCorrupted
            ? new NoteLoadResult([], WasCorrupted: true, ErrorMessage: "Could not decrypt notes storage. Original file preserved.")
            : new NoteLoadResult(_notes.ToArray()));

    public Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default)
    {
        if (FailOnSave)
        {
            throw new System.IO.IOException("Simulated disk error in preview.");
        }

        _notes = [.. notes];
        return Task.CompletedTask;
    }

    public static async Task SeedScenarioAsync(NotesViewModel vm, string scenario, PreviewNoteStore? store = null)
    {
        var now = DateTimeOffset.UtcNow;
        switch (scenario.Trim().ToLowerInvariant())
        {
            case "empty":
                break;

            case "populated":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Project ideas\nImprove onboarding experience and keyboard hints.";
                await vm.BackToListCommand.ExecuteAsync(null);
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Meeting notes\nReview the latest notch geometry and motion timing.";
                await vm.BackToListCommand.ExecuteAsync(null);
                break;

            case "pinned":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Sprint priorities\nFinalize Quick Notes local encryption docs.";
                await vm.TogglePinActiveNoteCommand.ExecuteAsync(null);
                await vm.BackToListCommand.ExecuteAsync(null);
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Quick scratchpad\nRemember to test high-contrast focus outlines.";
                await vm.BackToListCommand.ExecuteAsync(null);
                break;

            case "editor":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Project ideas\n- Refined dark scrollbar\n- Keyboard-first Quick Notes\n- Local DPAPI encryption";
                vm.SetSaveState(NoteSaveState.Saved, "Saved");
                break;

            case "new-editor":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = string.Empty;
                vm.SetSaveState(NoteSaveState.Saved, "Saved");
                break;

            case "saving":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Draft architecture note\nUpdating debounced autosave flow.";
                vm.SetSaveState(NoteSaveState.Saving, "Saving…");
                break;

            case "save-error":
                if (store is not null)
                {
                    store.FailOnSave = true;
                }

                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Important note\nUnable to write to disk in preview.";
                await vm.SaveNowAsync();
                break;

            case "confirm-delete":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Temporary note\nConfirm before removing.";
                vm.RequestDeleteCommand.Execute(null);
                break;

            case "search":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Project ideas\nKeyboard navigation polish.";
                await vm.BackToListCommand.ExecuteAsync(null);
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Grocery list\nCoffee beans and oat milk.";
                await vm.BackToListCommand.ExecuteAsync(null);
                vm.SearchQuery = "project";
                break;

            case "char-limit":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = new string('A', NoteOptions.DefaultMaxCharactersPerNote + 12);
                break;

            case "corrupted":
                if (store is not null)
                {
                    store.ReturnCorrupted = true;
                }

                vm.IsStorageBlocked = true;
                vm.SetError("Could not decrypt notes storage. Original file preserved.");
                vm.SetSaveState(NoteSaveState.Error, "Storage error");
                break;

            case "selected":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Sprint priorities\nArrow-key selection indicator.";
                await vm.BackToListCommand.ExecuteAsync(null);
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Meeting notes\nReview the latest notch geometry.";
                await vm.BackToListCommand.ExecuteAsync(null);
                vm.SetSelectedIndex(0);
                break;

            case "no-results":
                await vm.CreateNoteCommand.ExecuteAsync(null);
                vm.EditorText = "Project ideas\nKeyboard navigation polish.";
                await vm.BackToListCommand.ExecuteAsync(null);
                vm.SearchQuery = "nonexistent";
                break;

            default:
                _ = now;
                break;
        }
    }
}
#endif
