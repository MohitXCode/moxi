namespace Moxi.App.ViewModels.Settings;

public enum SettingsSectionId
{
    General,
    Appearance,
    Widgets,
    Behavior,
    Shortcuts,
    Privacy,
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
        new("appearance-collapsed-title", SettingsSectionId.Appearance, "Show media titles when collapsed", "Display or hide active track titles in the collapsed notch for screen-sharing privacy.", ["media", "title", "collapsed", "privacy", "screen", "sharing", "hide"]),
        new("appearance-motion", SettingsSectionId.Appearance, "Motion intensity", "Choose Default, Subtle, or Off animations for the notch.", ["motion", "animation", "subtle", "off", "speed", "transitions"]),
        new("appearance-reset", SettingsSectionId.Appearance, "Reset appearance", "Restore theme, colors, opacity, geometry, collapsed title privacy, and motion to defaults.", ["reset", "default", "restore", "appearance"]),
        new("widgets-layout", SettingsSectionId.Widgets, "Widget navigation layout", "Reorder widgets and move them between Primary, More, and Hidden.", ["widgets", "navigation", "layout", "reorder", "hide", "restore", "primary", "more", "customize"]),
        new("widgets-default", SettingsSectionId.Widgets, "Default widget", "Choose the preferred opening widget when expanding the notch.", ["default", "opening", "widget", "startup", "home"]),
        new("widgets-auto-media", SettingsSectionId.Widgets, "Automatically show active media", "Switch to Media when playback starts and you are not using another widget.", ["media", "auto", "switch", "playback", "automatic"]),
        new("widgets-reset", SettingsSectionId.Widgets, "Reset widget layout", "Restore default widget order, visibility, and opening preferences.", ["reset", "widgets", "layout", "default", "restore"]),
        new("behavior-startup", SettingsSectionId.Behavior, "Launch with Windows", "Start Moxi automatically when you sign in to Windows (opt-in).", ["startup", "launch", "windows", "sign in", "boot", "autostart"]),
        new("behavior-start-hidden", SettingsSectionId.Behavior, "Start hidden in tray", "Launch Moxi silently in the system tray without showing the notch.", ["hidden", "tray", "startup", "silent", "minimized"]),
        new("behavior-monitor", SettingsSectionId.Behavior, "Display monitor", "Choose Primary, Active, or a specific connected display.", ["monitor", "display", "screen", "multi-monitor", "primary", "active"]),
        new("behavior-position", SettingsSectionId.Behavior, "Notch position", "Align the notch Center, Left, or Right with optional horizontal offset.", ["position", "align", "left", "right", "center", "offset"]),
        new("behavior-fullscreen", SettingsSectionId.Behavior, "Hide during fullscreen", "Automatically hide Moxi when a fullscreen app covers its monitor.", ["fullscreen", "game", "video", "hide", "suppress"]),
        new("behavior-reset", SettingsSectionId.Behavior, "Reset behavior", "Restore startup, display, positioning, and fullscreen preferences.", ["reset", "behavior", "default", "restore"]),
        new("shortcuts-toggle", SettingsSectionId.Shortcuts, "Toggle notch shortcut", "Customize the global keyboard shortcut that expands or collapses Moxi.", ["shortcut", "hotkey", "keyboard", "toggle", "expand", "ctrl", "alt", "space"]),
        new("shortcuts-visibility", SettingsSectionId.Shortcuts, "Show or hide shortcut", "Assign a global shortcut to show or hide Moxi in the tray.", ["shortcut", "hotkey", "hide", "show", "visibility"]),
        new("shortcuts-pin", SettingsSectionId.Shortcuts, "Toggle pin shortcut", "Assign a global shortcut to pin or unpin the notch.", ["shortcut", "hotkey", "pin", "unpin"]),
        new("shortcuts-settings", SettingsSectionId.Shortcuts, "Open Settings shortcut", "Assign a global shortcut to open the Settings window.", ["shortcut", "hotkey", "settings", "preferences"]),
        new("shortcuts-reset", SettingsSectionId.Shortcuts, "Reset shortcuts", "Restore default global keyboard shortcut assignments.", ["reset", "shortcuts", "hotkeys", "default", "restore"]),
        new("privacy-overview", SettingsSectionId.Privacy, "Privacy & Data overview", "Understand what Moxi stores locally, what stays in memory, and how data is cleared.", ["privacy", "local", "telemetry", "offline", "data", "security"]),
        new("privacy-clipboard", SettingsSectionId.Privacy, "Clipboard privacy", "Enable, pause, resume, clear, or disable opt-in memory-only clipboard monitoring.", ["clipboard", "privacy", "pause", "clear", "erase", "disable", "opt-in"]),
        new("privacy-storage", SettingsSectionId.Privacy, "Local data storage", "Inspect local storage status and approximate sizes for preferences, notes, and timer.", ["storage", "size", "disk", "memory", "notes", "timer", "shelf", "preferences"]),
        new("privacy-export", SettingsSectionId.Privacy, "Export Quick Notes", "Export Quick Notes locally to UTF-8 Markdown or JSON.", ["export", "notes", "markdown", "json", "backup"]),
        new("privacy-delete", SettingsSectionId.Privacy, "Clear or delete local data", "Clear clipboard or shelf memory, delete Quick Notes, reset Focus Timer, or reset preferences.", ["delete", "clear", "erase", "reset", "remove", "notes", "timer", "shelf"]),
        new("privacy-diagnostics", SettingsSectionId.Privacy, "Diagnostic report", "Generate, preview, copy, or save a strictly allowlisted privacy-safe diagnostic report.", ["diagnostics", "report", "support", "troubleshoot", "copy", "save"]),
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
