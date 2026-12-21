namespace Moxi.Core.Notes;

/// <summary>
/// Centralized limits and timing configuration for Quick Notes.
/// </summary>
public sealed record NoteOptions
{
    public const int DefaultMaxNotes = 100;
    public const int DefaultMaxCharactersPerNote = 20_000;
    public const int DefaultAutosaveDebounceMs = 500;

    public int MaxNotes { get; init; } = DefaultMaxNotes;

    public int MaxCharactersPerNote { get; init; } = DefaultMaxCharactersPerNote;

    public int AutosaveDebounceMs { get; init; } = DefaultAutosaveDebounceMs;
}

/// <summary>
/// Persistence status displayed inside the Quick Notes editor.
/// </summary>
public enum NoteSaveState
{
    Idle,
    Saving,
    Saved,
    Error,
}

/// <summary>
/// Immutable Quick Note entry stored locally on the user's device.
/// </summary>
public sealed record Note(
    Guid Id,
    string Content,
    bool IsPinned,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc)
{
    public string Title
    {
        get
        {
            var first = GetNonEmptyLine(0);
            return string.IsNullOrEmpty(first) ? "Untitled note" : first;
        }
    }

    public string Preview => GetNonEmptyLine(1);

    public int CharacterCount => Content.Length;

    private string GetNonEmptyLine(int targetIndex)
    {
        if (string.IsNullOrEmpty(Content))
        {
            return string.Empty;
        }

        var found = 0;
        var start = 0;
        while (start < Content.Length)
        {
            var nl = Content.IndexOf('\n', start);
            var end = nl >= 0 ? nl : Content.Length;
            var line = Content.AsSpan(start, end - start).Trim();
            if (!line.IsEmpty)
            {
                if (found == targetIndex)
                {
                    return line.ToString();
                }

                found++;
            }

            if (nl < 0)
            {
                break;
            }

            start = nl + 1;
        }

        return string.Empty;
    }
}

/// <summary>
/// Versioned JSON envelope written inside the protected local notes store.
/// </summary>
public sealed record NoteStorageSnapshot
{
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    public List<Note> Notes { get; init; } = [];
}

/// <summary>
/// Result returned when loading notes from local storage.
/// </summary>
public sealed record NoteLoadResult(
    IReadOnlyList<Note> Notes,
    bool WasCorrupted = false,
    string? BackupPath = null,
    string? ErrorMessage = null);

/// <summary>
/// Formats relative modification timestamps compactly for the Notes list.
/// </summary>
public static class NoteTimestampFormatter
{
    public static string FormatRelative(DateTimeOffset updatedAtUtc, DateTimeOffset nowUtc)
    {
        var elapsed = nowUtc - updatedAtUtc;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "Just now";
        }

        if (elapsed < TimeSpan.FromHours(1))
        {
            return $"{(int)elapsed.TotalMinutes}m";
        }

        if (elapsed < TimeSpan.FromDays(1))
        {
            return $"{(int)elapsed.TotalHours}h";
        }

        if (elapsed < TimeSpan.FromDays(7))
        {
            return $"{(int)elapsed.TotalDays}d";
        }

        return updatedAtUtc.LocalDateTime.ToString("MMM d", System.Globalization.CultureInfo.CurrentCulture);
    }
}
