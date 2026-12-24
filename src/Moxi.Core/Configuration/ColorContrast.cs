namespace Moxi.Core.Configuration;

/// <summary>
/// RGB triplet derived for notch surfaces, foregrounds, borders, and controls.
/// </summary>
public sealed record NotchColorPalette(
    bool IsLightBackground,
    (byte R, byte G, byte B) PrimaryText,
    (byte R, byte G, byte B) SecondaryText,
    (byte R, byte G, byte B) MutedText,
    (byte R, byte G, byte B) ElevatedSurface,
    (byte R, byte G, byte B) SecondarySurface,
    (byte A, byte R, byte G, byte B) SubtleBorder,
    (byte A, byte R, byte G, byte B) HoverSurface,
    (byte A, byte R, byte G, byte B) PressedSurface,
    (byte A, byte R, byte G, byte B) ScrollThumb,
    (byte R, byte G, byte B) AccentOnSurface);

/// <summary>
/// Pure WCAG 2.1 relative luminance and contrast helpers shared between production rendering
/// (<c>ThemeService</c>), the live Settings preview (<c>AppearanceSettingsViewModel</c>), and tests.
/// </summary>
public static class ColorContrast
{
    public const double NormalTextAaRatio = 4.5;
    public const double LargeTextOrUiAaRatio = 3.0;

    private static readonly (byte R, byte G, byte B) LightPrimaryText = (0xF7, 0xF7, 0xF5);
    private static readonly (byte R, byte G, byte B) LightSecondaryText = (0xA9, 0xB0, 0xC0);
    private static readonly (byte R, byte G, byte B) LightMutedText = (0x94, 0x9C, 0xB0);

    private static readonly (byte R, byte G, byte B) DarkPrimaryText = (0x14, 0x16, 0x1F);
    private static readonly (byte R, byte G, byte B) DarkSecondaryText = (0x4E, 0x55, 0x66);
    private static readonly (byte R, byte G, byte B) DarkMutedText = (0x5D, 0x64, 0x75);

    public static double GetRelativeLuminance(byte r, byte g, byte b)
    {
        static double ToLinear(byte channel)
        {
            var srgb = channel / 255.0;
            return srgb <= 0.03928
                ? srgb / 12.92
                : Math.Pow((srgb + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * ToLinear(r)) + (0.7152 * ToLinear(g)) + (0.0722 * ToLinear(b));
    }

    public static double GetContrastRatio((byte R, byte G, byte B) foreground, (byte R, byte G, byte B) background)
    {
        var l1 = GetRelativeLuminance(foreground.R, foreground.G, foreground.B);
        var l2 = GetRelativeLuminance(background.R, background.G, background.B);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    /// <summary>
    /// Chooses dark or light ink by selecting whichever achieves higher WCAG contrast against the base color.
    /// For translucent backgrounds this evaluates the base notch color conservatively; composited contrast
    /// depends on the unknown desktop wallpaper behind the notch.
    /// </summary>
    public static bool ShouldUseDarkForeground((byte R, byte G, byte B) background)
    {
        var contrastWithDark = GetContrastRatio(DarkPrimaryText, background);
        var contrastWithLight = GetContrastRatio(LightPrimaryText, background);
        return contrastWithDark > contrastWithLight;
    }

    public static NotchColorPalette DeriveNotchPalette(string? backgroundHex, string? accentHex = null)
    {
        var bg = AppearanceValidator.TryParseRgb(backgroundHex, out var br, out var bgG, out var bb)
            ? (R: br, G: bgG, B: bb)
            : (R: (byte)0x07, G: (byte)0x08, B: (byte)0x0A);

        var accent = AppearanceValidator.TryParseRgb(accentHex, out var ar, out var ag, out var ab)
            ? (R: ar, G: ag, B: ab)
            : (R: (byte)0x7A, G: (byte)0x97, B: (byte)0xFF);

        var useDarkText = ShouldUseDarkForeground(bg);

        if (useDarkText)
        {
            var secondary = EnsureContrast(DarkSecondaryText, bg, NormalTextAaRatio, fallback: DarkPrimaryText);
            var muted = EnsureContrast(DarkMutedText, bg, NormalTextAaRatio, fallback: DarkPrimaryText);
            var accentOnSurface = EnsureContrast(accent, bg, LargeTextOrUiAaRatio, fallback: DarkPrimaryText);

            return new NotchColorPalette(
                IsLightBackground: true,
                PrimaryText: DarkPrimaryText,
                SecondaryText: secondary,
                MutedText: muted,
                ElevatedSurface: ShiftColor(bg, -14),
                SecondarySurface: ShiftColor(bg, -24),
                SubtleBorder: (0x26, 0x00, 0x00, 0x00),
                HoverSurface: (0x18, 0x00, 0x00, 0x00),
                PressedSurface: (0x29, 0x00, 0x00, 0x00),
                ScrollThumb: (0x45, 0x00, 0x00, 0x00),
                AccentOnSurface: accentOnSurface);
        }
        else
        {
            var secondary = EnsureContrast(LightSecondaryText, bg, NormalTextAaRatio, fallback: (0xF5, 0xF5, 0xF7));
            var muted = EnsureContrast(LightMutedText, bg, NormalTextAaRatio, fallback: (0xD4, 0xD4, 0xDC));
            var accentOnSurface = EnsureContrast(accent, bg, LargeTextOrUiAaRatio, fallback: LightPrimaryText);

            return new NotchColorPalette(
                IsLightBackground: false,
                PrimaryText: LightPrimaryText,
                SecondaryText: secondary,
                MutedText: muted,
                ElevatedSurface: ShiftColor(bg, 11),
                SecondarySurface: ShiftColor(bg, 17),
                SubtleBorder: (0x24, 0xFF, 0xFF, 0xFF),
                HoverSurface: (0x1A, 0xFF, 0xFF, 0xFF),
                PressedSurface: (0x2B, 0xFF, 0xFF, 0xFF),
                ScrollThumb: (0x45, 0xFF, 0xFF, 0xFF),
                AccentOnSurface: accentOnSurface);
        }
    }

    private static (byte R, byte G, byte B) EnsureContrast(
        (byte R, byte G, byte B) candidate,
        (byte R, byte G, byte B) background,
        double targetRatio,
        (byte R, byte G, byte B) fallback)
    {
        if (GetContrastRatio(candidate, background) >= targetRatio)
        {
            return candidate;
        }

        // Step linearly toward the high-contrast fallback until target WCAG ratio is satisfied.
        for (var step = 1; step <= 10; step++)
        {
            var t = step / 10.0;
            var blended = (
                R: (byte)Math.Round(candidate.R + ((fallback.R - candidate.R) * t)),
                G: (byte)Math.Round(candidate.G + ((fallback.G - candidate.G) * t)),
                B: (byte)Math.Round(candidate.B + ((fallback.B - candidate.B) * t)));
            if (GetContrastRatio(blended, background) >= targetRatio)
            {
                return blended;
            }
        }

        return fallback;
    }

    private static (byte R, byte G, byte B) ShiftColor((byte R, byte G, byte B) color, int delta) =>
        (
            R: (byte)Math.Clamp(color.R + delta, 0, 255),
            G: (byte)Math.Clamp(color.G + delta, 0, 255),
            B: (byte)Math.Clamp(color.B + delta, 0, 255));
}
