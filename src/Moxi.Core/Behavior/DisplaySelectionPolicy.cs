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
        double edgeMarginDip = 0,
        double? visibleWidthDip = null)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var clampedMargin = Math.Max(0, edgeMarginDip);
        var clampedOffset = Math.Clamp(offsetDip, BehaviorSettings.MinHorizontalOffsetDip, BehaviorSettings.MaxHorizontalOffsetDip);
        var top = monitor.DipTop;

        if (monitor.DipWidth > 0 && monitor.DipWidth < hostWidthDip)
        {
            var visibleWidth = Math.Min(monitor.DipWidth, Math.Max(40.0, visibleWidthDip ?? hostWidthDip));
            var halfVisible = visibleWidth / 2.0;
            var minCenter = monitor.DipLeft + halfVisible + clampedMargin;
            var maxCenter = monitor.DipLeft + monitor.DipWidth - halfVisible - clampedMargin;
            if (minCenter > maxCenter)
            {
                minCenter = maxCenter = monitor.DipLeft + (monitor.DipWidth / 2.0);
            }

            var anchorCenter = position switch
            {
                HorizontalNotchPosition.Left => monitor.DipLeft + clampedMargin + halfVisible,
                HorizontalNotchPosition.Right => monitor.DipLeft + monitor.DipWidth - clampedMargin - halfVisible,
                _ => monitor.DipLeft + (monitor.DipWidth / 2.0),
            };

            var center = Math.Clamp(anchorCenter + clampedOffset, minCenter, maxCenter);
            return new WindowPlacement(center - (hostWidthDip / 2.0), top, hostWidthDip, hostHeightDip);
        }

        var minLeft = monitor.DipLeft;
        var maxLeft = Math.Max(minLeft, monitor.DipLeft + monitor.DipWidth - hostWidthDip);

        var anchorLeft = position switch
        {
            HorizontalNotchPosition.Left => monitor.DipLeft + clampedMargin,
            HorizontalNotchPosition.Right => monitor.DipLeft + monitor.DipWidth - hostWidthDip - clampedMargin,
            _ => monitor.DipLeft + ((monitor.DipWidth - hostWidthDip) / 2.0),
        };

        var left = Math.Clamp(anchorLeft + clampedOffset, minLeft, maxLeft);
        return new WindowPlacement(left, top, hostWidthDip, hostHeightDip);
    }

    /// <summary>
    /// Computes the maximum collapsed notch body width in DIPs that fits within both the selected
    /// monitor's DIP bounds (accounting for DPI scale, horizontal alignment, offset, and left/right shoulders)
    /// and the host window's own shoulder-inset capacity.
    /// </summary>
    public static double CalculateAvailableCollapsedBodyWidth(
        DisplayInfo monitor,
        double hostWidthDip,
        double shoulderWidthDip,
        HorizontalNotchPosition position,
        int offsetDip,
        double edgeMarginDip = 0)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var safeShoulders = Math.Max(0.0, shoulderWidthDip) * 2.0;
        var hostBodyCapacity = Math.Max(40.0, hostWidthDip - safeShoulders);

        if (monitor.DipWidth <= 0 || double.IsNaN(monitor.DipWidth) || double.IsInfinity(monitor.DipWidth))
        {
            return hostBodyCapacity;
        }

        if (monitor.DipWidth < hostWidthDip)
        {
            // When the target monitor is narrower than the fixed host window, the visible body is
            // bounded directly by the monitor's DIP width minus both shoulders and edge margins.
            var clampedMargin = Math.Max(0.0, edgeMarginDip) * 2.0;
            return Math.Max(40.0, Math.Min(hostBodyCapacity, monitor.DipWidth - safeShoulders - clampedMargin));
        }

        var placement = CalculatePlacement(monitor, hostWidthDip, 1.0, position, offsetDip, edgeMarginDip);
        var hostCenter = placement.Left + (hostWidthDip / 2.0);
        var distToLeft = hostCenter - monitor.DipLeft;
        var distToRight = (monitor.DipLeft + monitor.DipWidth) - hostCenter;
        var symmetricSpan = Math.Max(0.0, Math.Min(distToLeft, distToRight) * 2.0);

        return Math.Max(40.0, Math.Min(hostBodyCapacity, symmetricSpan - safeShoulders));
    }

    /// <summary>
    /// Computes clamped top-edge window coordinates in physical pixels (rounded) for direct
    /// <c>SetWindowPos</c> placement across mixed-DPI multi-monitor topologies without double DPI scaling.
    /// </summary>
    public static (int X, int Y, int Width, int Height) CalculatePhysicalPlacement(
        DisplayInfo monitor,
        double hostWidthDip,
        double hostHeightDip,
        HorizontalNotchPosition position,
        int offsetDip,
        double edgeMarginDip = 0,
        double? visibleWidthDip = null)
    {
        ArgumentNullException.ThrowIfNull(monitor);

        var scaleX = monitor.EffectiveDpiScaleX;
        var scaleY = monitor.EffectiveDpiScaleY;
        var physWidth = Math.Max(1, (int)Math.Round(hostWidthDip * scaleX));
        var physHeight = Math.Max(1, (int)Math.Round(hostHeightDip * scaleY));
        var physMargin = Math.Max(0, (int)Math.Round(edgeMarginDip * scaleX));
        var clampedOffsetDip = Math.Clamp(offsetDip, BehaviorSettings.MinHorizontalOffsetDip, BehaviorSettings.MaxHorizontalOffsetDip);
        var physOffset = clampedOffsetDip * scaleX;
        var y = (int)Math.Round(monitor.BoundsTop);

        if (monitor.Width > 0 && monitor.Width < physWidth)
        {
            var visiblePhys = Math.Min(monitor.Width, Math.Max(40.0 * scaleX, (visibleWidthDip ?? hostWidthDip) * scaleX));
            var halfVisible = visiblePhys / 2.0;
            var minCenter = monitor.BoundsLeft + halfVisible + physMargin;
            var maxCenter = monitor.BoundsLeft + monitor.Width - halfVisible - physMargin;
            if (minCenter > maxCenter)
            {
                minCenter = maxCenter = monitor.BoundsLeft + (monitor.Width / 2.0);
            }

            var anchorCenter = position switch
            {
                HorizontalNotchPosition.Left => monitor.BoundsLeft + physMargin + halfVisible,
                HorizontalNotchPosition.Right => monitor.BoundsLeft + monitor.Width - physMargin - halfVisible,
                _ => monitor.BoundsLeft + (monitor.Width / 2.0),
            };

            var center = Math.Clamp(anchorCenter + physOffset, minCenter, maxCenter);
            var narrowX = (int)Math.Round(center - (physWidth / 2.0));
            return (narrowX, y, physWidth, physHeight);
        }

        var minLeft = (int)Math.Round(monitor.BoundsLeft);
        var maxLeft = Math.Max(minLeft, (int)Math.Round(monitor.BoundsLeft + monitor.Width) - physWidth);

        var anchorLeft = position switch
        {
            HorizontalNotchPosition.Left => monitor.BoundsLeft + physMargin,
            HorizontalNotchPosition.Right => monitor.BoundsLeft + monitor.Width - physWidth - physMargin,
            _ => monitor.BoundsLeft + ((monitor.Width - physWidth) / 2.0),
        };

        var x = Math.Clamp((int)Math.Round(anchorLeft + physOffset), minLeft, maxLeft);
        return (x, y, physWidth, physHeight);
    }

    /// <summary>
    /// Computes monitor-aware physical pixel placement for the Settings window, preserving the
    /// destination monitor's working area, clamping dimensions safely on small working areas,
    /// handling negative virtual coordinates, and falling back cleanly when a monitor is removed
    /// or a window spans multiple displays.
    /// </summary>
    public static (int X, int Y, int Width, int Height, DisplayInfo SelectedMonitor) CalculateSettingsWindowPlacement(
        IReadOnlyList<DisplayInfo> displays,
        int currentLeftPhys,
        int currentTopPhys,
        int currentWidthPhys,
        int currentHeightPhys,
        double preferredWidthDip,
        double preferredHeightDip,
        double minWidthDip,
        double minHeightDip,
        string? preferredDeviceName = null)
    {
        ArgumentNullException.ThrowIfNull(displays);
        if (displays.Count == 0)
        {
            throw new ArgumentException("At least one display is required.", nameof(displays));
        }

        DisplayInfo? target = null;
        if (!string.IsNullOrWhiteSpace(preferredDeviceName))
        {
            target = FindByDeviceName(displays, preferredDeviceName);
        }

        target ??= SelectMonitorByOverlapOrNearest(
            displays,
            currentLeftPhys,
            currentTopPhys,
            Math.Max(1, currentWidthPhys),
            Math.Max(1, currentHeightPhys));

        var scaleX = target.EffectiveDpiScaleX;
        var scaleY = target.EffectiveDpiScaleY;
        var workLeft = (int)Math.Round(target.EffectiveWorkLeft);
        var workTop = (int)Math.Round(target.EffectiveWorkTop);
        var workWidth = Math.Max(1, (int)Math.Round(target.EffectiveWorkWidth));
        var workHeight = Math.Max(1, (int)Math.Round(target.EffectiveWorkHeight));

        var minPhysW = Math.Max(1, (int)Math.Round(minWidthDip * scaleX));
        var minPhysH = Math.Max(1, (int)Math.Round(minHeightDip * scaleY));
        var prefPhysW = Math.Max(minPhysW, (int)Math.Round(preferredWidthDip * scaleX));
        var prefPhysH = Math.Max(minPhysH, (int)Math.Round(preferredHeightDip * scaleY));

        var desiredW = currentWidthPhys > 0 ? Math.Max(minPhysW, currentWidthPhys) : prefPhysW;
        var desiredH = currentHeightPhys > 0 ? Math.Max(minPhysH, currentHeightPhys) : prefPhysH;

        var finalW = workWidth < minPhysW ? workWidth : Math.Clamp(desiredW, minPhysW, workWidth);
        var finalH = workHeight < minPhysH ? workHeight : Math.Clamp(desiredH, minPhysH, workHeight);

        var maxLeft = Math.Max(workLeft, workLeft + workWidth - finalW);
        var maxTop = Math.Max(workTop, workTop + workHeight - finalH);

        var x = Math.Clamp(currentLeftPhys, workLeft, maxLeft);
        var y = Math.Clamp(currentTopPhys, workTop, maxTop);

        return (x, y, finalW, finalH, target);
    }

    private static DisplayInfo SelectMonitorByOverlapOrNearest(
        IReadOnlyList<DisplayInfo> displays,
        int left,
        int top,
        int width,
        int height)
    {
        var right = left + width;
        var bottom = top + height;

        DisplayInfo? bestOverlapDisplay = null;
        long bestOverlapArea = 0;

        DisplayInfo? nearestDisplay = null;
        double bestDistanceSq = double.MaxValue;

        var centerX = left + (width / 2.0);
        var centerY = top + (height / 2.0);

        for (var i = 0; i < displays.Count; i++)
        {
            var d = displays[i];
            var dLeft = (int)Math.Round(d.BoundsLeft);
            var dTop = (int)Math.Round(d.BoundsTop);
            var dRight = (int)Math.Round(d.BoundsLeft + d.Width);
            var dBottom = (int)Math.Round(d.BoundsTop + d.Height);

            var overlapW = Math.Max(0, Math.Min(right, dRight) - Math.Max(left, dLeft));
            var overlapH = Math.Max(0, Math.Min(bottom, dBottom) - Math.Max(top, dTop));
            var area = (long)overlapW * overlapH;

            if (area > bestOverlapArea)
            {
                bestOverlapArea = area;
                bestOverlapDisplay = d;
            }

            var clampedX = Math.Clamp(centerX, dLeft, dRight);
            var clampedY = Math.Clamp(centerY, dTop, dBottom);
            var dx = centerX - clampedX;
            var dy = centerY - clampedY;
            var distSq = (dx * dx) + (dy * dy);
            if (distSq < bestDistanceSq)
            {
                bestDistanceSq = distSq;
                nearestDisplay = d;
            }
        }

        return bestOverlapDisplay ?? nearestDisplay ?? NotchPlacementCalculator.SelectMonitor(displays)!;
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
