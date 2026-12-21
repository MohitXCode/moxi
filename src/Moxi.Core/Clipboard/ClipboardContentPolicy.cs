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

    /// <summary>
    /// Evaluates Windows' <c>CanIncludeInHistory</c> marker conservatively:
    /// missing allows eligible content; explicitly non-zero allows; zero, malformed,
    /// unreadable, null, or unsupported representations all reject.
    /// </summary>
    public static bool EvaluateCanIncludeInHistory(bool markerPresent, object? markerData)
    {
        if (!markerPresent)
        {
            return true;
        }

        if (markerData is Stream stream)
        {
            try
            {
                if (!stream.CanRead)
                {
                    return false;
                }

                if (stream.CanSeek)
                {
                    if (stream.Length < 4)
                    {
                        return false;
                    }

                    stream.Position = 0;
                }

                Span<byte> buffer = stackalloc byte[4];
                var totalRead = 0;
                while (totalRead < 4)
                {
                    var read = stream.Read(buffer[totalRead..]);
                    if (read <= 0)
                    {
                        return false;
                    }

                    totalRead += read;
                }

                return BitConverter.ToInt32(buffer) != 0;
            }
            catch (Exception ex) when (ex is ObjectDisposedException or NotSupportedException or IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                // Reject disposed, unreadable, unsupported, or failing marker streams conservatively.
                return false;
            }
        }

        // Reject null, malformed, or unsupported marker representations conservatively.
        return false;
    }
}
