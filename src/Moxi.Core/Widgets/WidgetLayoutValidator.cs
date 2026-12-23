namespace Moxi.Core.Widgets;

/// <summary>
/// Deterministically validates and normalizes <see cref="WidgetLayoutSettings"/>.
/// Handles missing entries, duplicates, unknown IDs, missing Home, excess Primary slots,
/// invalid placements, and newly introduced built-in widgets.
/// </summary>
public static class WidgetLayoutValidator
{
    private static readonly Dictionary<string, WidgetLayoutEntry> DefaultsById =
        WidgetLayoutSettings.DefaultEntries.ToDictionary(e => e.WidgetId, StringComparer.OrdinalIgnoreCase);

    public static WidgetLayoutSettings Normalize(WidgetLayoutSettings? settings)
    {
        var source = settings ?? new WidgetLayoutSettings();
        var rawEntries = source.Entries ?? WidgetLayoutSettings.DefaultEntries;

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var collected = new List<WidgetLayoutEntry>(WidgetLayoutSettings.DefaultEntries.Count);

        foreach (var entry in rawEntries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.WidgetId))
            {
                continue;
            }

            if (!DefaultsById.TryGetValue(entry.WidgetId.Trim(), out var canonical))
            {
                continue;
            }

            if (!seen.Add(canonical.WidgetId))
            {
                continue;
            }

            var placement = Enum.IsDefined(entry.Placement) ? entry.Placement : canonical.Placement;
            if (string.Equals(canonical.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase))
            {
                placement = WidgetPlacement.Primary;
            }

            collected.Add(new WidgetLayoutEntry(canonical.WidgetId, placement, entry.Order));
        }

        // Append any missing or newly introduced built-in widgets using their default placement.
        foreach (var defaultEntry in WidgetLayoutSettings.DefaultEntries)
        {
            if (seen.Add(defaultEntry.WidgetId))
            {
                collected.Add(defaultEntry);
            }
        }

        // Keep Home permanently first in Primary.
        WidgetLayoutEntry? home = null;
        var primaryRest = new List<WidgetLayoutEntry>(WidgetLayoutSettings.MaxPrimaryWidgets);
        var more = new List<WidgetLayoutEntry>(collected.Count);
        var hidden = new List<WidgetLayoutEntry>(collected.Count);

        for (var i = 0; i < collected.Count; i++)
        {
            var entry = collected[i];
            if (string.Equals(entry.WidgetId, WidgetLayoutSettings.HomeWidgetId, StringComparison.OrdinalIgnoreCase))
            {
                home = entry;
                continue;
            }

            switch (entry.Placement)
            {
                case WidgetPlacement.Primary:
                    primaryRest.Add(entry);
                    break;
                case WidgetPlacement.More:
                    more.Add(entry);
                    break;
                default:
                    hidden.Add(entry);
                    break;
            }
        }

        home ??= new WidgetLayoutEntry(WidgetLayoutSettings.HomeWidgetId, WidgetPlacement.Primary, 0);
        primaryRest.Sort(CompareEntries);
        more.Sort(CompareEntries);
        hidden.Sort(CompareEntries);

        // Demote excess Primary entries beyond MaxPrimaryWidgets (including Home) to the top of More.
        var maxOthers = WidgetLayoutSettings.MaxPrimaryWidgets - 1;
        if (primaryRest.Count > maxOthers)
        {
            var overflowCount = primaryRest.Count - maxOthers;
            for (var i = 0; i < overflowCount; i++)
            {
                more.Insert(i, primaryRest[maxOthers + i]);
            }

            primaryRest.RemoveRange(maxOthers, overflowCount);
        }

        var normalized = new List<WidgetLayoutEntry>(collected.Count)
        {
            new(home.WidgetId, WidgetPlacement.Primary, 0),
        };

        var order = 10;
        foreach (var item in primaryRest)
        {
            normalized.Add(new WidgetLayoutEntry(item.WidgetId, WidgetPlacement.Primary, order));
            order += 10;
        }

        foreach (var item in more)
        {
            normalized.Add(new WidgetLayoutEntry(item.WidgetId, WidgetPlacement.More, order));
            order += 10;
        }

        foreach (var item in hidden)
        {
            normalized.Add(new WidgetLayoutEntry(item.WidgetId, WidgetPlacement.Hidden, order));
            order += 10;
        }

        var defaultWidgetId = NormalizeDefaultWidgetId(source.DefaultWidgetId, normalized);
        return new WidgetLayoutSettings
        {
            Entries = normalized,
            DefaultWidgetId = defaultWidgetId,
            AutoShowActiveMedia = source.AutoShowActiveMedia,
        };
    }

    public static string NormalizeDefaultWidgetId(string? requestedId, IReadOnlyList<WidgetLayoutEntry> normalizedEntries)
    {
        if (string.IsNullOrWhiteSpace(requestedId)
            || string.Equals(requestedId.Trim(), WidgetLayoutSettings.AutomaticDefaultWidget, StringComparison.OrdinalIgnoreCase))
        {
            return WidgetLayoutSettings.AutomaticDefaultWidget;
        }

        var trimmed = requestedId.Trim();
        // Never allow sensitive widgets (Clipboard / Notes) to open automatically on hover.
        if (WidgetLayoutSettings.SensitiveWidgetIds.Contains(trimmed))
        {
            return WidgetLayoutSettings.AutomaticDefaultWidget;
        }

        var match = normalizedEntries.FirstOrDefault(e =>
            string.Equals(e.WidgetId, trimmed, StringComparison.OrdinalIgnoreCase));

        return match is not null && match.Placement != WidgetPlacement.Hidden
            ? match.WidgetId
            : WidgetLayoutSettings.AutomaticDefaultWidget;
    }

    public static WidgetPlacement GetPlacement(WidgetLayoutSettings settings, string widgetId)
    {
        var normalized = Normalize(settings);
        return normalized.Entries
            .FirstOrDefault(e => string.Equals(e.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase))
            ?.Placement ?? WidgetPlacement.More;
    }

    public static IReadOnlyList<WidgetLayoutEntry> GetGroup(WidgetLayoutSettings settings, WidgetPlacement placement) =>
        Normalize(settings).Entries
            .Where(e => e.Placement == placement)
            .OrderBy(e => e.Order)
            .ToArray();

    private static int CompareEntries(WidgetLayoutEntry x, WidgetLayoutEntry y)
    {
        var cmp = x.Order.CompareTo(y.Order);
        if (cmp != 0)
        {
            return cmp;
        }

        return DefaultsById[x.WidgetId].Order.CompareTo(DefaultsById[y.WidgetId].Order);
    }
}
