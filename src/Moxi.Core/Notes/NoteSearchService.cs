namespace Moxi.Core.Notes;

/// <summary>
/// Case-insensitive local search helper for Quick Notes.
/// </summary>
public static class NoteSearchService
{
    public static IReadOnlyList<Note> Filter(IReadOnlyList<Note> sortedNotes, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return sortedNotes;
        }

        var trimmed = query.Trim();
        return sortedNotes
            .Where(n =>
                n.Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase) ||
                n.Content.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }
}
