namespace Moxi.Core.Widgets;

/// <summary>
/// Pure navigation, auto-media switching, and layout mutation rules decoupled from WPF rendering.
/// </summary>
public static class WidgetNavigationPolicy
{
    public enum MoveOutcome
    {
        Applied,
        PrimaryFull,
        NotAllowed,
        NotFound,
    }

    public static bool CanHide(string widgetId) =>
        !string.Equals(widgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase);

    public static bool CanAutoSwitchToMedia(
        WidgetLayoutSettings layout,
        bool hasActiveMedia,
        string activeWidgetId,
        bool userManuallySelectedInSession,
        bool isDraggingOrFocused)
    {
        if (!hasActiveMedia || !layout.AutoShowActiveMedia || userManuallySelectedInSession || isDraggingOrFocused)
        {
            return false;
        }

        var normalized = WidgetLayoutValidator.Normalize(layout);
        if (WidgetLayoutValidator.GetPlacement(normalized, WidgetLayoutSettings.MediaWidgetId) == WidgetPlacement.Hidden)
        {
            return false;
        }

        // Only auto-switch from passive Home/Media states; never interrupt active productivity widgets.
        return string.Equals(activeWidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(activeWidgetId, WidgetLayoutSettings.MediaWidgetId, StringComparison.OrdinalIgnoreCase);
    }

    public static string ResolveDefaultWidgetId(WidgetLayoutSettings layout, bool hasActiveMedia)
    {
        var normalized = WidgetLayoutValidator.Normalize(layout);
        if (!string.Equals(normalized.DefaultWidgetId, WidgetLayoutSettings.AutomaticDefaultWidget, StringComparison.OrdinalIgnoreCase))
        {
            if (WidgetLayoutValidator.GetPlacement(normalized, normalized.DefaultWidgetId) != WidgetPlacement.Hidden
                && !WidgetLayoutSettings.SensitiveWidgetIds.Contains(normalized.DefaultWidgetId))
            {
                return normalized.DefaultWidgetId;
            }
        }

        if (hasActiveMedia
            && normalized.AutoShowActiveMedia
            && WidgetLayoutValidator.GetPlacement(normalized, WidgetLayoutSettings.MediaWidgetId) != WidgetPlacement.Hidden)
        {
            return WidgetLayoutSettings.MediaWidgetId;
        }

        return WidgetLayoutSettings.HomeWidgetId;
    }

    public static string ResolveFallbackWhenHidden(WidgetLayoutSettings layout, string currentWidgetId)
    {
        if (string.Equals(currentWidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase))
        {
            return WidgetLayoutSettings.HomeWidgetId;
        }

        var placement = WidgetLayoutValidator.GetPlacement(layout, currentWidgetId);
        return placement == WidgetPlacement.Hidden
            ? WidgetLayoutSettings.HomeWidgetId
            : currentWidgetId;
    }

    public static (MoveOutcome Outcome, WidgetLayoutSettings Updated) TryMoveToPlacement(
        WidgetLayoutSettings layout,
        string widgetId,
        WidgetPlacement targetPlacement,
        int? targetIndex = null)
    {
        var normalized = WidgetLayoutValidator.Normalize(layout);
        var entries = normalized.Entries.ToList();
        var existing = entries.FirstOrDefault(e => string.Equals(e.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return (MoveOutcome.NotFound, normalized);
        }

        var isHome = string.Equals(existing.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase);
        if (isHome && targetPlacement != WidgetPlacement.Primary)
        {
            return (MoveOutcome.NotAllowed, normalized);
        }

        var movingBetweenGroups = existing.Placement != targetPlacement;
        if (targetPlacement == WidgetPlacement.Primary && movingBetweenGroups)
        {
            var primaryCount = entries.Count(e => e.Placement == WidgetPlacement.Primary);
            if (primaryCount >= WidgetLayoutSettings.MaxPrimaryWidgets)
            {
                return (MoveOutcome.PrimaryFull, normalized);
            }
        }

        var primary = entries.Where(e => e.Placement == WidgetPlacement.Primary).OrderBy(e => e.Order).ToList();
        var more = entries.Where(e => e.Placement == WidgetPlacement.More).OrderBy(e => e.Order).ToList();
        var hidden = entries.Where(e => e.Placement == WidgetPlacement.Hidden).OrderBy(e => e.Order).ToList();

        List<WidgetLayoutEntry> sourceList = existing.Placement switch
        {
            WidgetPlacement.Primary => primary,
            WidgetPlacement.More => more,
            _ => hidden,
        };
        List<WidgetLayoutEntry> targetList = targetPlacement switch
        {
            WidgetPlacement.Primary => primary,
            WidgetPlacement.More => more,
            _ => hidden,
        };

        sourceList.Remove(existing);
        var updatedItem = existing with { Placement = targetPlacement };

        var minIndex = (targetPlacement == WidgetPlacement.Primary && !isHome) ? 1 : 0;
        var insertAt = targetIndex.HasValue
            ? Math.Clamp(targetIndex.Value, minIndex, targetList.Count)
            : targetList.Count;
        if (isHome)
        {
            insertAt = 0;
        }

        targetList.Insert(insertAt, updatedItem);

        var rebuilt = new List<WidgetLayoutEntry>(entries.Count);
        var order = 0;
        foreach (var item in primary)
        {
            rebuilt.Add(item with { Order = order });
            order += 10;
        }

        foreach (var item in more)
        {
            rebuilt.Add(item with { Order = order });
            order += 10;
        }

        foreach (var item in hidden)
        {
            rebuilt.Add(item with { Order = order });
            order += 10;
        }

        return (MoveOutcome.Applied, WidgetLayoutValidator.Normalize(normalized with { Entries = rebuilt }));
    }

    /// <summary>
    /// Converts a pointer drop position (hovered row index + before/after midpoint intent)
    /// into the final post-removal insertion index expected by <see cref="TryMoveToPlacement"/>.
    /// </summary>
    public static int ResolveDropInsertionIndex(
        int sourceIndex,
        int targetIndex,
        bool insertAfter,
        bool sameGroup,
        bool targetIsPrimary,
        bool sourceIsHome,
        int targetGroupCount)
    {
        var raw = insertAfter ? targetIndex + 1 : targetIndex;
        if (sameGroup && sourceIndex >= 0 && sourceIndex < raw)
        {
            raw--;
        }

        var minIndex = (targetIsPrimary && !sourceIsHome) ? 1 : 0;
        var maxIndex = sameGroup ? Math.Max(minIndex, targetGroupCount - 1) : Math.Max(minIndex, targetGroupCount);
        return Math.Clamp(raw, minIndex, maxIndex);
    }

    public static (MoveOutcome Outcome, WidgetLayoutSettings Updated) TryShiftWithinGroup(
        WidgetLayoutSettings layout,
        string widgetId,
        int delta)
    {
        var normalized = WidgetLayoutValidator.Normalize(layout);
        var existing = normalized.Entries.FirstOrDefault(e => string.Equals(e.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));
        if (existing is null)
        {
            return (MoveOutcome.NotFound, normalized);
        }

        if (string.Equals(existing.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase))
        {
            return (MoveOutcome.NotAllowed, normalized);
        }

        var group = WidgetLayoutValidator.GetGroup(normalized, existing.Placement).ToList();
        var index = group.FindIndex(e => string.Equals(e.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));
        var targetIndex = index + delta;
        var minIndex = existing.Placement == WidgetPlacement.Primary ? 1 : 0;

        if (targetIndex < minIndex || targetIndex >= group.Count)
        {
            return (MoveOutcome.NotAllowed, normalized);
        }

        return TryMoveToPlacement(normalized, widgetId, existing.Placement, targetIndex);
    }
}
