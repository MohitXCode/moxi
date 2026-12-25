using System.Globalization;
using Moxi.Core.Configuration;

namespace Moxi.Core.Media;

/// <summary>
/// Pure WCAG contrast normalization and metadata fallback helpers for the Media player.
/// </summary>
public static class MediaAccentPolicy
{
    public const string DefaultAccentHex = "#7A97FF";

    /// <summary>
    /// Normalizes a candidate hex accent color using <see cref="ColorContrast"/> so progress fills,
    /// seek thumb outlines, and status indicators achieve at least 3:1 contrast against the notch
    /// surface while preserving artwork hue where practical.
    /// </summary>
    public static string ResolveSafeAccentHex(
        string? candidateHex,
        string? notchBackgroundHex = null,
        double targetRatio = ColorContrast.LargeTextOrUiAaRatio)
    {
        var bg = AppearanceValidator.TryParseRgb(notchBackgroundHex, out var br, out var bgG, out var bb)
            ? (R: br, G: bgG, B: bb)
            : (R: (byte)0x12, G: (byte)0x14, B: (byte)0x1A);

        var fallback = ColorContrast.ShouldUseDarkForeground(bg)
            ? (R: (byte)0x2E, G: (byte)0x4A, B: (byte)0xC7)
            : (R: (byte)0x7A, G: (byte)0x97, B: (byte)0xFF);
        var fallbackHex = $"#{fallback.R:X2}{fallback.G:X2}{fallback.B:X2}";

        if (string.IsNullOrWhiteSpace(candidateHex))
        {
            return fallbackHex;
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
                return fallbackHex;
            }

            span = span[2..];
        }

        if (span.Length != 6
            || !byte.TryParse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            || !byte.TryParse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            || !byte.TryParse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return fallbackHex;
        }

        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var sat = max == 0 ? 0.0 : (max - min) / (double)max;

        // Very low-saturation grayscale or near-black (<24) cannot preserve a meaningful hue.
        if (sat < 0.16 || max < 24)
        {
            return fallbackHex;
        }

        // Near-white on dark backgrounds or near-black on light backgrounds falls back to the contrast-safe accent.
        if ((min > 232 && max > 240 && !ColorContrast.ShouldUseDarkForeground(bg))
            || (max < 24 && ColorContrast.ShouldUseDarkForeground(bg)))
        {
            return fallbackHex;
        }

        var safe = ColorContrast.EnsureContrast((r, g, b), bg, targetRatio, fallback);
        return $"#{safe.R:X2}{safe.G:X2}{safe.B:X2}";
    }

    public static string NormalizeTitle(string? title) =>
        string.IsNullOrWhiteSpace(title) ? "Untitled track" : title.Trim();

    public static string NormalizeArtist(string? artist) =>
        string.IsNullOrWhiteSpace(artist) ? "Unknown artist" : artist.Trim();

    public static string NormalizeSource(string? sourceName) =>
        string.IsNullOrWhiteSpace(sourceName) ? "Media" : sourceName.Trim();
}
