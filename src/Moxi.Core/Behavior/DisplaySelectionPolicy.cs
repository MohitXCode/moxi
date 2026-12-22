using Moxi.Core.Platform;

namespace Moxi.Core.Behavior;

/// <summary>
/// Resolves target display selection and clamped horizontal notch placement in DIPs.
/// </summary>
public static class DisplaySelectionPolicy
{
    public const string ModePrimary = "Primary";
    public const string ModeActive = "Active";
    public const string ModeSpecific = "Specific";

    /// <summary>
    /// Resolves the target monitor using Primary, Active, or Specific strategy.
    /// Preserves the preferred device name by falling back to Primary when unavailable.
    /// </summary>
    public static DisplayInfo? ResolveDisplay(
        IReadOnlyList<DisplayInfo> displays,
        string? monitorMode,
        string? preferredDeviceName,
        string? activeDeviceName = null)
    {
        if (displays is null || displays.Count == 0)
        {
            return null;
        }

        if (string.Equals(monitorMode, ModeActive, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(activeDeviceName))
        {
            var active = FindByDeviceName(displays, activeDeviceName);
            if (active is not null)
            {
                return active;
            }
        }

        if (string.Equals(monitorMode, ModeSpecific, StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            var specific = FindByDeviceName(displays, preferredDeviceName);
            if (specific is not null)
            {
                return specific;
            }
        }

        return NotchPlacementCalculator.SelectMonitor(displays, preferredDeviceName: null);
    }

    public static bool IsPreferredDisplayAvailable(IReadOnlyList<DisplayInfo> displays, string? preferredDeviceName) =>
        !string.IsNullOrWhiteSpace(preferredDeviceName) && FindByDeviceName(displays, preferredDeviceName) is not null;

    /// <summary>
    /// Computes clamped top-edge window coordinates in DIPs respecting horizontal alignment,
    /// constrained offset, and the expanded host window width (including shoulders/margins).
    /// </summary>
    public static WindowPlacement CalculatePlacement(
        DisplayInfo monitor,
        double hostWidthDip,
        double hostHeightDip,
        HorizontalNotchPosition position,
        int offsetDip,
        double edgeMarginDip = 0)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var clampedMargin = Math.Max(0, edgeMarginDip);
        var minLeft = monitor.DipLeft;
        var maxLeft = Math.Max(minLeft, monitor.DipLeft + monitor.DipWidth - hostWidthDip);

        var anchorLeft = position switch
        {
            HorizontalNotchPosition.Left => monitor.DipLeft + clampedMargin,
            HorizontalNotchPosition.Right => monitor.DipLeft + monitor.DipWidth - hostWidthDip - clampedMargin,
            _ => monitor.DipLeft + ((monitor.DipWidth - hostWidthDip) / 2.0),
        };

        var clampedOffset = Math.Clamp(offsetDip, BehaviorSettings.MinHorizontalOffsetDip, BehaviorSettings.MaxHorizontalOffsetDip);
        var left = Math.Clamp(anchorLeft + clampedOffset, minLeft, maxLeft);
        var top = monitor.DipTop;

        return new WindowPlacement(left, top, hostWidthDip, hostHeightDip);
    }

    private static DisplayInfo? FindByDeviceName(IReadOnlyList<DisplayInfo> displays, string deviceName)
    {
        for (var i = 0; i < displays.Count; i++)
        {
            if (string.Equals(displays[i].DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
            {
                return displays[i];
            }
        }

        return null;
    }
}
