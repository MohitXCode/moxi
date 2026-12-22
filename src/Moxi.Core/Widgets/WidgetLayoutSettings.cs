namespace Moxi.Core.Widgets;

/// <summary>
/// Persisted placement and sort order for a single widget identified by its stable ID.
/// </summary>
public sealed record WidgetLayoutEntry(
    string WidgetId,
    WidgetPlacement Placement,
    int Order);

/// <summary>
/// User-configurable widget navigation layout and opening preferences persisted inside <c>MoxiSettings</c>.
/// </summary>
public sealed record WidgetLayoutSettings
{
    public const int MaxPrimaryWidgets = 4;
    public const string AutomaticDefaultWidget = "auto";

    public const string HomeWidgetId = "moxi.clock";
    public const string MediaWidgetId = "moxi.media";
    public const string NotesWidgetId = "moxi.notes";
    public const string TimerWidgetId = "moxi.timer";
    public const string ClipboardWidgetId = "moxi.clipboard";
    public const string ShelfWidgetId = "moxi.shelf";
    public const string CalendarWidgetId = "moxi.calendar";
    public const string MonitorWidgetId = "moxi.monitor";

    public static readonly IReadOnlyList<WidgetLayoutEntry> DefaultEntries =
    [
        new(HomeWidgetId, WidgetPlacement.Primary, 0),
        new(MediaWidgetId, WidgetPlacement.Primary, 10),
        new(NotesWidgetId, WidgetPlacement.Primary, 20),
        new(TimerWidgetId, WidgetPlacement.Primary, 30),
        new(ClipboardWidgetId, WidgetPlacement.More, 40),
        new(ShelfWidgetId, WidgetPlacement.More, 50),
        new(CalendarWidgetId, WidgetPlacement.More, 60),
        new(MonitorWidgetId, WidgetPlacement.More, 70),
    ];

    public static readonly IReadOnlySet<string> SensitiveWidgetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ClipboardWidgetId,
        NotesWidgetId,
    };

    public IReadOnlyList<WidgetLayoutEntry> Entries { get; init; } = DefaultEntries;

    /// <summary>Gets the preferred opening widget ID, or <c>auto</c> for existing dynamic behavior.</summary>
    public string DefaultWidgetId { get; init; } = AutomaticDefaultWidget;

    /// <summary>Gets a value indicating whether newly active media may automatically switch into focus when permitted.</summary>
    public bool AutoShowActiveMedia { get; init; } = true;

    public bool Equals(WidgetLayoutSettings? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        return AutoShowActiveMedia == other.AutoShowActiveMedia
            && string.Equals(DefaultWidgetId, other.DefaultWidgetId, StringComparison.Ordinal)
            && Entries.SequenceEqual(other.Entries);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(AutoShowActiveMedia);
        hash.Add(DefaultWidgetId, StringComparer.Ordinal);
        foreach (var entry in Entries)
        {
            hash.Add(entry);
        }

        return hash.ToHashCode();
    }
}
