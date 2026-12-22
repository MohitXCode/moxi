using System.Globalization;

namespace Moxi.Core.Configuration;

/// <summary>
/// Validates and clamps <see cref="AppearanceSettings"/> values to safe visual and hit-testing bounds.
/// </summary>
public static class AppearanceValidator
{
    public static AppearanceSettings Normalize(AppearanceSettings? settings)
    {
        var source = settings ?? new AppearanceSettings();
        return source with
        {
            AccentColorHex = TryNormalizeHex(source.AccentColorHex, out var accent) ? accent : AppearanceSettings.DefaultAccentHex,
            NotchBackgroundHex = TryNormalizeHex(source.NotchBackgroundHex, out var bg) ? bg : AppearanceSettings.DefaultBackgroundHex,
            NotchBackgroundOpacity = Math.Clamp(
                double.IsNaN(source.NotchBackgroundOpacity) || double.IsInfinity(source.NotchBackgroundOpacity)
                    ? AppearanceSettings.DefaultBackgroundOpacity
                    : source.NotchBackgroundOpacity,
                AppearanceSettings.MinBackgroundOpacity,
                AppearanceSettings.MaxBackgroundOpacity),
            CollapsedWidth = Math.Clamp(source.CollapsedWidth, AppearanceSettings.MinCollapsedWidth, AppearanceSettings.MaxCollapsedWidth),
            CollapsedHeight = Math.Clamp(source.CollapsedHeight, AppearanceSettings.MinCollapsedHeight, AppearanceSettings.MaxCollapsedHeight),
            CollapsedCornerRadius = Math.Clamp(source.CollapsedCornerRadius, AppearanceSettings.MinCollapsedCornerRadius, AppearanceSettings.MaxCollapsedCornerRadius),
            ExpandedCornerRadius = Math.Clamp(source.ExpandedCornerRadius, AppearanceSettings.MinExpandedCornerRadius, AppearanceSettings.MaxExpandedCornerRadius),
            MotionMode = NormalizeMotionMode(source.MotionMode),
        };
    }

    public static string NormalizeMotionMode(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "subtle" => "Subtle",
        "off" => "Off",
        _ => AppearanceSettings.DefaultMotionMode,
    };

    /// <summary>
    /// Validates and canonicalizes a 6-digit RGB hexadecimal color (accepts optional leading '#').
    /// </summary>
    public static bool TryNormalizeHex(string? input, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var span = input.AsSpan().Trim();
        if (span.StartsWith("#"))
        {
            span = span[1..];
        }

        if (span.Length != 6)
        {
            return false;
        }

        if (!uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            return false;
        }

        normalized = $"#{value:X6}";
        return true;
    }

    public static bool TryParseRgb(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (!TryNormalizeHex(hex, out var normalized))
        {
            return false;
        }

        var raw = uint.Parse(normalized.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        r = (byte)((raw >> 16) & 0xFF);
        g = (byte)((raw >> 8) & 0xFF);
        b = (byte)(raw & 0xFF);
        return true;
    }
}
