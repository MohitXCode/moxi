using System.Text;

namespace Moxi.Core.Clipboard;

/// <summary>
/// Immutable in-memory entry representing a plain-text clipboard snapshot.
/// </summary>
public sealed record ClipboardEntry(
    Guid Id,
    string Text,
    DateTimeOffset CopiedAtUtc,
    bool IsPinned = false)
{
    public int ByteCount => Encoding.UTF8.GetByteCount(Text);

    public string PreviewText => BuildPreview(Text, 96);

    public string DisplayPreview => BuildPreview(Text, 160);

    public string AccessibleSummary => BuildPreview(Text, 48);

    private static string BuildPreview(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Collapse newlines and repeated whitespace for a clean single-line row preview
        // without modifying the stored raw Text copied back to the clipboard.
        var builder = new StringBuilder(Math.Min(value.Length, maxLength + 1));
        var previousWasSpace = false;

        for (var i = 0; i < value.Length && builder.Length < maxLength; i++)
        {
            var ch = value[i];
            if (char.IsWhiteSpace(ch))
            {
                if (!previousWasSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                    previousWasSpace = true;
                }
            }
            else
            {
                builder.Append(ch);
                previousWasSpace = false;
            }
        }

        var result = builder.ToString().TrimEnd();
        return value.Length > maxLength && result.Length >= maxLength - 3 ? $"{result}…" : result;
    }
}
