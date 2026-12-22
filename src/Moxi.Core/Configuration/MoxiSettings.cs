using Moxi.Core.Behavior;
using Moxi.Core.Shortcuts;
using Moxi.Core.Widgets;

namespace Moxi.Core.Configuration;

/// <summary>
/// Application-wide settings persisted locally by the host.
/// </summary>
public sealed record MoxiSettings
{
    public const int CurrentSchemaVersion = 4;
    public const string DefaultTheme = "System";
    public const string DefaultMonitorMode = "Primary";
    public const int DefaultHoverDelayMs = 100;
    public const int MinHoverDelayMs = 0;
    public const int MaxHoverDelayMs = 1000;
    public const int DefaultCollapseDelayMs = 350;
    public const int MinCollapseDelayMs = 100;
    public const int MaxCollapseDelayMs = 3000;

    /// <summary>Gets the persisted configuration schema version.</summary>
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Gets the preferred UI theme (System, Dark, or Light).</summary>
    public string Theme { get; init; } = DefaultTheme;

    /// <summary>Gets the target monitor strategy (Primary or Active).</summary>
    public string MonitorMode { get; init; } = DefaultMonitorMode;

    /// <summary>Gets the optional device name of the preferred display monitor.</summary>
    public string? PreferredMonitorDeviceName { get; init; }

    /// <summary>Gets a value indicating whether hovering over the notch expands it.</summary>
    public bool HoverToExpand { get; init; } = true;

    /// <summary>Gets the hover expansion intent delay in milliseconds (0–1000).</summary>
    public int HoverDelayMs { get; init; } = DefaultHoverDelayMs;

    /// <summary>Gets the automatic collapse delay in milliseconds after pointer exit (100–3000).</summary>
    public int CollapseDelayMs { get; init; } = DefaultCollapseDelayMs;

    /// <summary>Gets a value indicating whether Moxi starts with Windows.</summary>
    public bool LaunchAtStartup { get; init; }

    /// <summary>Gets a value indicating whether non-essential animations should be minimized.</summary>
    public bool RespectReducedMotion { get; init; } = true;

    /// <summary>Gets a value indicating whether optional update checks are enabled.</summary>
    public bool CheckForUpdates { get; init; }

    /// <summary>Gets the preferred first day of week for the Calendar widget (System, Monday, or Sunday).</summary>
    public string CalendarFirstDayOfWeek { get; init; } = "System";

    /// <summary>Gets a value indicating whether ISO-8601 week numbers are displayed in the Calendar widget.</summary>
    public bool CalendarShowWeekNumbers { get; init; }

    /// <summary>Gets appearance and personalization preferences.</summary>
    public AppearanceSettings Appearance { get; init; } = new();

    /// <summary>Gets widget navigation layout and opening preferences.</summary>
    public WidgetLayoutSettings Widgets { get; init; } = new();

    /// <summary>Gets startup, display positioning, and fullscreen behavior preferences.</summary>
    public BehaviorSettings Behavior { get; init; } = new();

    /// <summary>Gets customizable global keyboard shortcut bindings.</summary>
    public ShortcutSettings Shortcuts { get; init; } = ShortcutSettings.CreateDefault();
}
