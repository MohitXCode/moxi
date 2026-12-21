namespace Moxi.Core.Notes;

/// <summary>
/// Asynchronous local persistence abstraction for Quick Notes.
/// </summary>
public interface INoteStore
{
    Task<NoteLoadResult> LoadAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(IReadOnlyList<Note> notes, CancellationToken cancellationToken = default);
}
