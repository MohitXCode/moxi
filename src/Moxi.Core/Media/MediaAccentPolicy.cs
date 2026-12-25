using System.Globalization;

namespace Moxi.Core.Media;

/// <summary>
/// Pure accent contrast normalization and metadata fallback helpers for the Media player.
/// </summary>
public static class MediaAccentPolicy
{
    public const string DefaultAccentHex = "#7A97FF";

    /// <summary>
    /// Normalizes a candidate hex accent color so it maintains readable contrast on dark notch
    /// surfaces (#07080A / #12141A) and avoids almost-black, almost-white, or invalid values.
    /// </summary>
    public static string ResolveSafeAccentHex(string? candidateHex)
    {
        if (string.IsNullOrWhiteSpace(candidateHex))
        {
            return DefaultAccentHex;
        }

        var span = candidateHex.AsSpan().Trim();
        if (span.StartsWith('#'))
        {
            span = span[1..];
        }

        if (span.Length == 8)
        {
            if (!byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var a) || a < 128)
            {
                return DefaultAccentHex;
            }

            span = span[2..];
        }

        if (span.Length != 6
            || !byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return DefaultAccentHex;
        }

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var sat = max == 0 ? 0.0 : (max - min) / (double)max;

        // Low-saturation grayscale or near-black / near-white falls back to the approved Moxi accent.
        if (sat < 0.16 || max < 64 || (min > 232 && max > 240))
        {
            return DefaultAccentHex;
        }

        // Lift dark accents slightly for WCAG-friendly contrast on #07080A while preserving valid curated accents (#7A97FF, #4361EE).
        var nr = Math.Max((int)r, 88);
        var ng = Math.Max((int)g, 88);
        var nb = Math.Max((int)b, 88);
        if (max >= 120)
        {
            return $"#{r:X2}{g:X2}{b:X2}";
        }

        return $"#{nr:X2}{ng:X2}{nb:X2}";
    }

    public static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "Untitled track" : title.Trim();

    public static string NormalizeArtist(string? artist) =>
        string.IsNullOrWhiteSpace(artist) ? "Unknown artist" : artist.Trim();

    public static string NormalizeSource(string? sourceName) =>
        string.IsNullOrWhiteSpace(sourceName) ? "Media" : sourceName.Trim();
}
