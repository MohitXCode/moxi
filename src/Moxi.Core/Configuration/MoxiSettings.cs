namespace Moxi.Core.Configuration;

/// <summary>
/// Application-wide settings persisted locally by the host.
/// </summary>
public sealed record MoxiSettings
{
    public const string DefaultTheme = "System";
    public const string DefaultMonitorMode = "Primary";

    /// <summary>Gets the preferred UI theme (System, Dark, or Light).</summary>
    public string Theme { get; init; } = DefaultTheme;

    /// <summary>Gets the target monitor strategy (Primary or Active).</summary>
    public string MonitorMode { get; init; } = DefaultMonitorMode;

    /// <summary>Gets the optional device name of the preferred display monitor.</summary>
    public string? PreferredMonitorDeviceName { get; init; }

    /// <summary>Gets a value indicating whether hovering over the notch expands it.</summary>
    public bool HoverToExpand { get; init; } = true;

    /// <summary>Gets a value indicating whether Moxi starts with Windows.</summary>
    public bool LaunchAtStartup { get; init; }

    /// <summary>Gets a value indicating whether non-essential animations should be minimized.</summary>
    public bool RespectReducedMotion { get; init; } = true;

    /// <summary>Gets a value indicating whether optional update checks are enabled.</summary>
    public bool CheckForUpdates { get; init; }
}
