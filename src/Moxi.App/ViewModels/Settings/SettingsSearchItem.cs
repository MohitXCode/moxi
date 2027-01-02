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
    IReadOnlyList<string> Keywords,
    string GroupLabel = "")
{
    public string SectionLabel => SettingsSearchCatalog.GetSectionLabel(Section);

    public string BadgeLabel => string.IsNullOrWhiteSpace(GroupLabel)
        ? SectionLabel
        : $"{SectionLabel} · {GroupLabel}";

    public bool Matches(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        var trimmed = query.Trim();
        var terms = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return terms.Length > 0 && ScoreMatch(trimmed, terms) > 0;
    }

    internal int ScoreMatch(string trimmedQuery, string[] terms)
    {
        for (var i = 0; i < terms.Length; i++)
        {
            if (!MatchesSingleTerm(terms[i]))
            {
                return 0;
            }
        }

        // Deterministic relevance ranking: exact > prefix > substring title > keyword > section/description.
        if (Title.Equals(trimmedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return 1000;
        }

        if (Title.StartsWith(trimmedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return 800;
        }

        if (Title.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return 600;
        }

        if (ContainsExactKeyword(trimmedQuery))
        {
            return 500;
        }

        if (ContainsPrefixKeyword(trimmedQuery))
        {
            return 400;
        }

        if (AllTermsInTitle(terms))
        {
            return 350;
        }

        if (ContainsSubstringKeyword(trimmedQuery) || AllTermsInKeywords(terms))
        {
            return 250;
        }

        if (SectionLabel.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase)
            || GroupLabel.Contains(trimmedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return 150;
        }

        return 100;
    }

    private bool ContainsExactKeyword(string query)
    {
        for (var i = 0; i < Keywords.Count; i++)
        {
            if (Keywords[i].Equals(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private bool ContainsPrefixKeyword(string query)
    {
        for (var i = 0; i < Keywords.Count; i++)
        {
            if (Keywords[i].StartsWith(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private bool ContainsSubstringKeyword(string query)
    {
        for (var i = 0; i < Keywords.Count; i++)
        {
            if (Keywords[i].Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private bool AllTermsInTitle(string[] terms)
    {
        for (var i = 0; i < terms.Length; i++)
        {
            if (!Title.Contains(terms[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private bool AllTermsInKeywords(string[] terms)
    {
        for (var i = 0; i < terms.Length; i++)
        {
            if (!ContainsSubstringKeyword(terms[i]))
            {
                return false;
            }
        }

        return true;
    }

    private bool MatchesSingleTerm(string term)
    {
        if (Title.Contains(term, StringComparison.OrdinalIgnoreCase)
            || Description.Contains(term, StringComparison.OrdinalIgnoreCase)
            || SectionLabel.Contains(term, StringComparison.OrdinalIgnoreCase)
            || (!string.IsNullOrWhiteSpace(GroupLabel) && GroupLabel.Contains(term, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        return ContainsSubstringKeyword(term);
    }
}

public static class SettingsSearchCatalog
{
    public static string GetSectionLabel(SettingsSectionId section) => section switch
    {
        SettingsSectionId.General => "General",
        SettingsSectionId.Appearance => "Appearance",
        SettingsSectionId.Widgets => "Widgets",
        SettingsSectionId.Behavior => "Behavior",
        SettingsSectionId.Shortcuts => "Shortcuts",
        SettingsSectionId.Privacy => "Privacy & Data",
        SettingsSectionId.About => "About",
        _ => section.ToString(),
    };

    public static readonly IReadOnlyList<SettingsSearchItem> Items =
    [
        new("hover-expand", SettingsSectionId.General, "Hover to expand", "Automatically open the notch when your pointer rests on it.", ["hover", "expand", "open", "pointer", "mouse", "interaction", "auto"], "Interaction"),
        new("hover-delay", SettingsSectionId.General, "Hover expansion delay", "How long the pointer waits before expanding the notch.", ["hover", "delay", "ms", "intent", "speed", "timing", "wait"], "Interaction"),
        new("collapse-delay", SettingsSectionId.General, "Collapse delay", "How long the notch waits before closing after your pointer leaves.", ["collapse", "close", "hide", "delay", "ms", "auto", "timing"], "Interaction"),
        new("reduced-motion", SettingsSectionId.General, "Respect reduced motion", "Minimize animations when Windows reduced motion is enabled.", ["motion", "animation", "reduce", "accessibility", "a11y", "windows"], "Accessibility"),
        new("calendar-first-day", SettingsSectionId.General, "First day of week", "Choose System default, Monday, or Sunday for the Calendar grid.", ["calendar", "week", "monday", "sunday", "first day", "start"], "Calendar"),
        new("calendar-week-numbers", SettingsSectionId.General, "Show ISO week numbers", "Display ISO-8601 week numbers alongside the Calendar grid.", ["calendar", "week", "iso", "numbers", "wk"], "Calendar"),
        new("appearance-theme", SettingsSectionId.Appearance, "Theme", "Switch between System, Dark, and Light themes.", ["theme", "dark", "light", "system", "appearance", "mode", "color"], "Theme"),
        new("appearance-accent", SettingsSectionId.Appearance, "Accent color", "Choose a curated accent preset or enter a custom hex color.", ["accent", "color", "hex", "highlight", "preset", "appearance"], "Colors & Surface"),
        new("appearance-background", SettingsSectionId.Appearance, "Notch surface", "Customize the notch background color and surface opacity.", ["background", "surface", "opacity", "transparency", "color", "hex"], "Colors & Surface"),
        new("appearance-geometry", SettingsSectionId.Appearance, "Notch geometry", "Adjust collapsed width, height, and corner radius bounds.", ["width", "height", "size", "radius", "corner", "geometry", "shape"], "Geometry"),
        new("appearance-collapsed-title", SettingsSectionId.Appearance, "Show media titles when collapsed", "Display or hide active track titles in the collapsed notch for screen-sharing privacy.", ["media", "title", "collapsed", "privacy", "screen", "sharing", "hide"], "Collapsed notch"),
        new("appearance-motion", SettingsSectionId.Appearance, "Motion intensity", "Choose Default, Subtle, or Off animations for the notch.", ["motion", "animation", "subtle", "off", "speed", "transitions", "reduced"], "Motion"),
        new("appearance-reset", SettingsSectionId.Appearance, "Reset appearance", "Restore theme, colors, opacity, geometry, collapsed title privacy, and motion to defaults.", ["reset", "default", "restore", "appearance"], "Motion"),
        new("widgets-layout", SettingsSectionId.Widgets, "Widget navigation layout", "Reorder widgets and move them between Primary, More, and Hidden.", ["widgets", "navigation", "layout", "reorder", "organize", "hide", "restore", "primary", "more", "hidden", "customize"], "Layout"),
        new("widgets-default", SettingsSectionId.Widgets, "Default widget", "Choose the preferred opening widget when expanding the notch.", ["default", "default widget", "opening", "widget", "startup", "home"], "Preferences"),
        new("widgets-auto-media", SettingsSectionId.Widgets, "Automatically show active media", "Switch to Media when playback starts and you are not using another widget.", ["media", "auto", "automatic", "automatic media", "switch", "playback"], "Preferences"),
        new("widgets-reset", SettingsSectionId.Widgets, "Reset widget layout", "Restore default widget order, visibility, and opening preferences.", ["reset", "reset layout", "widgets", "layout", "default", "restore"], "Preferences"),
        new("behavior-startup", SettingsSectionId.Behavior, "Launch with Windows", "Start Moxi automatically when you sign in to Windows (opt-in).", ["startup", "launch", "windows", "sign in", "boot", "autostart"], "Startup"),
        new("behavior-start-hidden", SettingsSectionId.Behavior, "Start hidden in tray", "Launch Moxi silently in the system tray without showing the notch.", ["hidden", "tray", "startup", "silent", "minimized"], "Startup"),
        new("behavior-monitor", SettingsSectionId.Behavior, "Display monitor", "Choose Primary, Active, or a specific connected display.", ["monitor", "display", "screen", "multi-monitor", "primary", "active"], "Display & Position"),
        new("behavior-position", SettingsSectionId.Behavior, "Notch position", "Align the notch Center, Left, or Right with optional horizontal offset.", ["position", "align", "left", "right", "center", "offset"], "Display & Position"),
        new("behavior-fullscreen", SettingsSectionId.Behavior, "Hide during fullscreen", "Automatically hide Moxi when a fullscreen app covers its monitor.", ["fullscreen", "game", "video", "hide", "suppress"], "Fullscreen"),
        new("behavior-reset", SettingsSectionId.Behavior, "Reset behavior", "Restore startup, display, positioning, and fullscreen preferences.", ["reset", "behavior", "default", "restore"], "Fullscreen"),
        new("shortcuts-toggle", SettingsSectionId.Shortcuts, "Toggle notch shortcut", "Customize the global keyboard shortcut that expands or collapses Moxi.", ["shortcut", "hotkey", "keyboard", "toggle", "expand", "ctrl", "alt", "space"], "Global Hotkeys"),
        new("shortcuts-visibility", SettingsSectionId.Shortcuts, "Show or hide shortcut", "Assign a global shortcut to show or hide Moxi in the tray.", ["shortcut", "hotkey", "hide", "show", "visibility"], "Global Hotkeys"),
        new("shortcuts-pin", SettingsSectionId.Shortcuts, "Toggle pin shortcut", "Assign a global shortcut to pin or unpin the notch.", ["shortcut", "hotkey", "pin", "unpin"], "Global Hotkeys"),
        new("shortcuts-settings", SettingsSectionId.Shortcuts, "Open Settings shortcut", "Assign a global shortcut to open the Settings window.", ["shortcut", "hotkey", "settings", "preferences"], "Global Hotkeys"),
        new("shortcuts-reset", SettingsSectionId.Shortcuts, "Reset shortcuts", "Restore default global keyboard shortcut assignments.", ["reset", "shortcuts", "hotkeys", "default", "restore"], "Global Hotkeys"),
        new("privacy-overview", SettingsSectionId.Privacy, "Privacy & Data overview", "Your data stays on this device: local processing, zero telemetry, and memory-only session storage.", ["privacy", "local", "telemetry", "offline", "data", "security"], "Overview"),
        new("privacy-storage", SettingsSectionId.Privacy, "Local data & storage", "Inspect local storage status, clipboard history, File Shelf, Quick Notes, Focus Timer, and settings.", ["storage", "size", "disk", "memory", "clipboard", "history", "shelf", "notes", "timer", "preferences", "pause", "clear", "delete", "reset", "remove"], "Local Data"),
        new("privacy-export", SettingsSectionId.Privacy, "Export Quick Notes", "Export Quick Notes locally as unencrypted UTF-8 Markdown or JSON.", ["export", "notes", "markdown", "json", "backup"], "Export"),
        new("privacy-diagnostics", SettingsSectionId.Privacy, "Diagnostic report", "Generate, review, copy, or save a strictly allowlisted privacy-safe diagnostic report.", ["diagnostics", "report", "support", "troubleshoot", "copy", "save"], "Diagnostics"),
        new("about-version", SettingsSectionId.About, "About Moxi", "Application version, development channel, and MIT open-source license.", ["about", "version", "channel", "license", "mit"], "Product"),
        new("about-project", SettingsSectionId.About, "Project resources", "Open the Moxi GitHub repository, documentation, and changelog.", ["github", "repository", "documentation", "docs", "changelog"], "Project"),
        new("about-support", SettingsSectionId.About, "Support & security", "Report an issue or review Moxi security reporting guidelines.", ["support", "issue", "bug", "security", "report"], "Support"),
        new("about-legal", SettingsSectionId.About, "Legal & privacy notices", "Review MIT License, Privacy Policy, and third-party notices.", ["legal", "license", "mit", "privacy", "notices", "third-party"], "Legal"),
    ];

    public static IReadOnlyList<SettingsSearchItem> Search(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var trimmed = query.Trim();
        var terms = trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            return [];
        }

        var scored = new List<(SettingsSearchItem Item, int Score, int Index)>(Items.Count);
        for (var i = 0; i < Items.Count; i++)
        {
            var item = Items[i];
            var score = item.ScoreMatch(trimmed, terms);
            if (score > 0)
            {
                scored.Add((item, score, i));
            }
        }

        if (scored.Count == 0)
        {
            return [];
        }

        scored.Sort(static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        var result = new SettingsSearchItem[scored.Count];
        for (var i = 0; i < scored.Count; i++)
        {
            result[i] = scored[i].Item;
        }

        return result;
    }
}
