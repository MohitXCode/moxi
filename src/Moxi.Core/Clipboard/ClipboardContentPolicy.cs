namespace Moxi.Core.Clipboard;

/// <summary>
/// Decides whether a clipboard update is eligible for temporary in-memory capture.
/// </summary>
public static class ClipboardContentPolicy
{
    public static bool IsEligible(
        string? text,
        bool isExcludedBySource,
        bool canIncludeInHistory,
        ClipboardOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (isExcludedBySource || !canIncludeInHistory)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (text.Length > options.MaxEntryCharacters)
        {
            return false;
        }

        return true;
    }
}
