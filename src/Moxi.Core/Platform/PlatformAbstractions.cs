namespace Moxi.Core.Platform;

/// <summary>
/// Provides information about an attached display monitor.
/// Coordinates and pixel dimensions are in physical pixels; DPI scales convert physical pixels to WPF DIPs (96 DPI).
/// </summary>
public sealed record DisplayInfo(
    string DeviceName,
    bool IsPrimary,
    double Width,
    double Height,
    double DpiScaleX,
    double DpiScaleY,
    double BoundsLeft = 0,
    double BoundsTop = 0,
    double? WorkLeft = null,
    double? WorkTop = null,
    double? WorkWidth = null,
    double? WorkHeight = null)
{
    public double EffectiveDpiScaleX => DpiScaleX > 0 ? DpiScaleX : 1.0;

    public double EffectiveDpiScaleY => DpiScaleY > 0 ? DpiScaleY : 1.0;

    /// <summary>Gets the monitor left edge in WPF device-independent units (DIPs).</summary>
    public double DipLeft => BoundsLeft / EffectiveDpiScaleX;

    /// <summary>Gets the monitor top edge in WPF device-independent units (DIPs).</summary>
    public double DipTop => BoundsTop / EffectiveDpiScaleY;

    /// <summary>Gets the monitor width in WPF device-independent units (DIPs).</summary>
    public double DipWidth => Width / EffectiveDpiScaleX;

    /// <summary>Gets the monitor height in WPF device-independent units (DIPs).</summary>
    public double DipHeight => Height / EffectiveDpiScaleY;

    /// <summary>Gets the working-area left edge in physical pixels.</summary>
    public double EffectiveWorkLeft => WorkLeft ?? BoundsLeft;

    /// <summary>Gets the working-area top edge in physical pixels.</summary>
    public double EffectiveWorkTop => WorkTop ?? BoundsTop;

    /// <summary>Gets the working-area width in physical pixels.</summary>
    public double EffectiveWorkWidth => WorkWidth ?? Width;

    /// <summary>Gets the working-area height in physical pixels.</summary>
    public double EffectiveWorkHeight => WorkHeight ?? Height;
}

/// <summary>
/// Computed window placement in WPF device-independent units (DIPs).
/// </summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height);

/// <summary>
/// Computes top-center notch window coordinates across single, multi-monitor, and mixed-DPI topologies.
/// </summary>
public static class NotchPlacementCalculator
{
    public static DisplayInfo? SelectMonitor(
        IReadOnlyList<DisplayInfo> displays,
        string? preferredDeviceName = null)
    {
        if (displays is null || displays.Count == 0)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            for (var i = 0; i < displays.Count; i++)
            {
                if (string.Equals(displays[i].DeviceName, preferredDeviceName, StringComparison.OrdinalIgnoreCase))
                {
                    return displays[i];
                }
            }
        }

        for (var i = 0; i < displays.Count; i++)
        {
            if (displays[i].IsPrimary)
            {
                return displays[i];
            }
        }

        return displays[0];
    }

    public static WindowPlacement CalculateTopCenter(
        DisplayInfo monitor,
        double windowWidthDip,
        double windowHeightDip)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var left = monitor.DipLeft + ((monitor.DipWidth - windowWidthDip) / 2.0);
        var top = monitor.DipTop;
        return new WindowPlacement(left, top, windowWidthDip, windowHeightDip);
    }

    /// <summary>
    /// Converts a physical pixel value to WPF device-independent units (DIPs).
    /// </summary>
    public static double PhysicalToDip(double physicalPixels, double dpiScale) =>
        physicalPixels / (dpiScale > 0 ? dpiScale : 1.0);

    /// <summary>
    /// Converts WPF device-independent units (DIPs) to physical pixels.
    /// </summary>
    public static double DipToPhysical(double dip, double dpiScale) =>
        dip * (dpiScale > 0 ? dpiScale : 1.0);
}

/// <summary>
/// Abstracts platform window placement, display enumeration, and motion preferences.
/// </summary>
public interface IPlatformWindowService
{
    event EventHandler? DisplaySettingsChanged;

    event EventHandler? SystemSuspended;

    event EventHandler? SystemResumed;

    event EventHandler? SessionLocked;

    event EventHandler? SessionUnlocked;

    event EventHandler? ReducedMotionChanged { add { } remove { } }

    IReadOnlyList<DisplayInfo> GetDisplays();

    bool ShouldReduceMotion();
}

/// <summary>
/// Resolves application storage paths without coupling core logic to OS APIs.
/// </summary>
public interface IAppPaths
{
    string ConfigDirectory { get; }

    string SettingsFilePath { get; }

    bool IsSandboxed => false;
}
