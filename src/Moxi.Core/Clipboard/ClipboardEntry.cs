using System.Globalization;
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

    private static string BuildPreview(string value, int maxElements)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Collapse newlines/whitespace and truncate on Unicode grapheme-cluster boundaries
        // without modifying the stored raw Text copied back to the clipboard.
        var builder = new StringBuilder(Math.Min(value.Length, maxElements * 2));
        var enumerator = StringInfo.GetTextElementEnumerator(value);
        var elementCount = 0;
        var previousWasSpace = false;
        var omittedMeaningfulContent = false;

        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            if (IsWhitespaceElement(element))
            {
                if (!previousWasSpace && builder.Length > 0 && elementCount < maxElements)
                {
                    builder.Append(' ');
                    elementCount++;
                    previousWasSpace = true;
                }

                continue;
            }

            if (elementCount >= maxElements)
            {
                omittedMeaningfulContent = true;
                break;
            }

            builder.Append(element);
            elementCount++;
            previousWasSpace = false;
        }

        var result = builder.ToString().TrimEnd();
        return omittedMeaningfulContent ? $"{result}…" : result;
    }

    private static bool IsWhitespaceElement(string element)
    {
        for (var i = 0; i < element.Length; i++)
        {
            if (!char.IsWhiteSpace(element[i]))
            {
                return false;
            }
        }

        return true;
    }
}
