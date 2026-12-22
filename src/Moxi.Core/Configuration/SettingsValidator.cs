using Moxi.Core.Behavior;
using Moxi.Core.Shortcuts;
using Moxi.Core.Widgets;

namespace Moxi.Core.Configuration;

/// <summary>
/// Normalizes and clamps <see cref="MoxiSettings"/> values to safe, supported ranges.
/// </summary>
public static class SettingsValidator
{
    public static MoxiSettings Normalize(MoxiSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return settings with
        {
            SchemaVersion = settings.SchemaVersion < MoxiSettings.CurrentSchemaVersion ? MoxiSettings.CurrentSchemaVersion : settings.SchemaVersion,
            Theme = NormalizeTheme(settings.Theme),
            MonitorMode = NormalizeMonitorMode(settings.MonitorMode),
            HoverDelayMs = Math.Clamp(settings.HoverDelayMs, MoxiSettings.MinHoverDelayMs, MoxiSettings.MaxHoverDelayMs),
            CollapseDelayMs = Math.Clamp(settings.CollapseDelayMs, MoxiSettings.MinCollapseDelayMs, MoxiSettings.MaxCollapseDelayMs),
            CalendarFirstDayOfWeek = NormalizeCalendarFirstDay(settings.CalendarFirstDayOfWeek),
            Appearance = AppearanceValidator.Normalize(settings.Appearance),
            Widgets = WidgetLayoutValidator.Normalize(settings.Widgets),
            Behavior = BehaviorValidator.Normalize(settings.Behavior),
            Shortcuts = ShortcutValidator.Normalize(settings.Shortcuts),
        };
    }

    public static string NormalizeTheme(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "dark" => "Dark",
        "light" => "Light",
        _ => MoxiSettings.DefaultTheme,
    };

    public static string NormalizeMonitorMode(string? value) => value?.Trim() switch
    {
        "Active" => DisplaySelectionPolicy.ModeActive,
        "Specific" => DisplaySelectionPolicy.ModeSpecific,
        _ => DisplaySelectionPolicy.ModePrimary,
    };

    public static string NormalizeCalendarFirstDay(string? value) => value?.Trim() switch
    {
        "Monday" => "Monday",
        "Sunday" => "Sunday",
        _ => "System",
    };
}
