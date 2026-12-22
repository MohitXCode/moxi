namespace Moxi.Core.Behavior;

/// <summary>
/// Horizontal alignment of the notch along the selected monitor's top edge.
/// </summary>
public enum HorizontalNotchPosition
{
    Center,
    Left,
    Right,
}

/// <summary>
/// Persisted startup, positioning, and fullscreen suppression preferences.
/// All opt-in behaviors default to disabled to preserve existing behavior.
/// </summary>
public sealed record BehaviorSettings
{
    public const int MinHorizontalOffsetDip = -400;
    public const int MaxHorizontalOffsetDip = 400;

    /// <summary>Gets a value indicating whether Moxi starts hidden in the system tray.</summary>
    public bool StartHiddenInTray { get; init; }

    /// <summary>Gets a value indicating whether Moxi hides automatically during fullscreen apps on its monitor.</summary>
    public bool HideInFullscreen { get; init; }

    /// <summary>Gets the horizontal placement along the top edge of the target monitor.</summary>
    public HorizontalNotchPosition HorizontalPosition { get; init; } = HorizontalNotchPosition.Center;

    /// <summary>Gets the constrained horizontal offset in DIPs (-400 to +400).</summary>
    public int HorizontalOffsetDip { get; init; }

    /// <summary>
    /// Gets a value indicating whether the user explicitly opted into Windows startup registration
    /// under the Phase 10D startup model. Legacy <c>LaunchAtStartup</c> values alone do not silently
    /// create a new OS registration without explicit opt-in.
    /// </summary>
    public bool StartupOptInConfirmed { get; init; }
}

/// <summary>
/// Normalizes and clamps <see cref="BehaviorSettings"/> to safe, supported values.
/// </summary>
public static class BehaviorValidator
{
    public static BehaviorSettings Normalize(BehaviorSettings? settings)
    {
        if (settings is null)
        {
            return new BehaviorSettings();
        }

        var position = Enum.IsDefined(settings.HorizontalPosition)
            ? settings.HorizontalPosition
            : HorizontalNotchPosition.Center;

        return settings with
        {
            HorizontalPosition = position,
            HorizontalOffsetDip = Math.Clamp(
                settings.HorizontalOffsetDip,
                BehaviorSettings.MinHorizontalOffsetDip,
                BehaviorSettings.MaxHorizontalOffsetDip),
        };
    }
}

/// <summary>
/// Reconciled state of Moxi's per-user Windows startup registration.
/// </summary>
public enum StartupRegistrationState
{
    Disabled,
    Enabled,
    DisabledByUser,
    Stale,
    MissingExecutable,
    OwnershipConflict,
    Unavailable,
}

/// <summary>
/// Result returned when inspecting or modifying Moxi's startup registration.
/// </summary>
public sealed record StartupRegistrationResult(
    bool Succeeded,
    StartupRegistrationState State,
    string Message);

/// <summary>
/// Platform abstraction for per-user startup registration without administrator privileges.
/// </summary>
public interface IStartupService
{
    StartupRegistrationResult GetState();

    StartupRegistrationResult SetEnabled(bool enabled);
}

/// <summary>
/// Platform abstraction for event-driven fullscreen detection on a specific monitor.
/// Implementations must never capture screen frames, inspect window contents, or store usage history.
/// </summary>
public interface IFullscreenService : IDisposable
{
    event EventHandler<bool>? FullscreenChanged;

    bool IsFullscreenActive { get; }

    bool Start(string? targetMonitorDeviceName, nint ownWindowHandle);

    void UpdateTargetMonitor(string? targetMonitorDeviceName);

    void StopMonitoring();
}
