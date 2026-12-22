namespace Moxi.App.ViewModels.Settings;

public enum SettingsSectionId
{
    General,
    Appearance,
    Widgets,
    About,
}

/// <summary>
/// Metadata describing a searchable setting or section entry inside the Settings window.
/// </summary>
public sealed record SettingsSearchItem(
    string Id,
    SettingsSectionId Section,
    string Title,
    string Description,
    IReadOnlyList<string> Keywords)
{
    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        var trimmed = query.Trim();
        return Title.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || Description.Contains(trimmed, StringComparison.OrdinalIgnoreCase)
            || Keywords.Any(k => k.Contains(trimmed, StringComparison.OrdinalIgnoreCase));
    }
}

public static class SettingsSearchCatalog
{
    public static readonly IReadOnlyList<SettingsSearchItem> Items =
    [
        new("hover-expand", SettingsSectionId.General, "Hover to expand", "Automatically open the notch when your pointer rests on it.", ["hover", "expand", "open", "pointer", "mouse", "interaction"]),
        new("hover-delay", SettingsSectionId.General, "Hover expansion delay", "How long the pointer waits before expanding the notch.", ["hover", "delay", "ms", "intent", "speed", "timing"]),
        new("collapse-delay", SettingsSectionId.General, "Collapse delay", "How long the notch waits before closing after your pointer leaves.", ["collapse", "close", "hide", "delay", "ms", "auto", "timing"]),
        new("reduced-motion", SettingsSectionId.General, "Respect reduced motion", "Minimize animations when Windows reduced motion is enabled.", ["motion", "animation", "reduce", "accessibility", "a11y"]),
        new("calendar-first-day", SettingsSectionId.General, "First day of week", "Choose System default, Monday, or Sunday for the Calendar grid.", ["calendar", "week", "monday", "sunday", "first day", "start"]),
        new("calendar-week-numbers", SettingsSectionId.General, "Show ISO week numbers", "Display ISO-8601 week numbers alongside the Calendar grid.", ["calendar", "week", "iso", "numbers", "wk"]),
        new("appearance-theme", SettingsSectionId.Appearance, "Theme", "Switch between System, Dark, and Light themes.", ["theme", "dark", "light", "system", "appearance", "mode"]),
        new("appearance-accent", SettingsSectionId.Appearance, "Accent color", "Choose a curated accent preset or enter a custom hex color.", ["accent", "color", "hex", "highlight", "preset", "appearance"]),
        new("appearance-background", SettingsSectionId.Appearance, "Notch surface", "Customize the notch background color and surface opacity.", ["background", "surface", "opacity", "transparency", "color", "hex"]),
        new("appearance-geometry", SettingsSectionId.Appearance, "Notch geometry", "Adjust collapsed width, height, and corner radius bounds.", ["width", "height", "size", "radius", "corner", "geometry", "shape"]),
        new("appearance-motion", SettingsSectionId.Appearance, "Motion intensity", "Choose Default, Subtle, or Off animations for the notch.", ["motion", "animation", "subtle", "off", "speed", "transitions"]),
        new("appearance-reset", SettingsSectionId.Appearance, "Reset appearance", "Restore theme, colors, opacity, geometry, and motion to defaults.", ["reset", "default", "restore", "appearance"]),
        new("widgets-layout", SettingsSectionId.Widgets, "Widget navigation layout", "Reorder widgets and move them between Primary, More, and Hidden.", ["widgets", "navigation", "layout", "reorder", "hide", "restore", "primary", "more", "customize"]),
        new("widgets-default", SettingsSectionId.Widgets, "Default widget", "Choose the preferred opening widget when expanding the notch.", ["default", "opening", "widget", "startup", "home"]),
        new("widgets-auto-media", SettingsSectionId.Widgets, "Automatically show active media", "Switch to Media when playback starts and you are not using another widget.", ["media", "auto", "switch", "playback", "automatic"]),
        new("widgets-reset", SettingsSectionId.Widgets, "Reset widget layout", "Restore default widget order, visibility, and opening preferences.", ["reset", "widgets", "layout", "default", "restore"]),
        new("about-version", SettingsSectionId.About, "About Moxi", "Application version, license, repository, documentation, and issue tracker.", ["about", "version", "license", "mit", "github", "docs", "changelog", "issue", "notices"]),
    ];

    public static IReadOnlyList<SettingsSearchItem> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        return Items.Where(item => item.Matches(query)).ToArray();
    }
}
