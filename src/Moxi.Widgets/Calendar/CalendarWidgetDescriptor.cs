using Moxi.Core.Widgets;

namespace Moxi.Widgets.Calendar;

/// <summary>
/// Built-in descriptor for Moxi's offline monthly Calendar widget.
/// </summary>
public sealed class CalendarWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.calendar";

    public string Id => WidgetId;

    public string DisplayName => "Calendar";

    public string Description => "Offline monthly calendar with regional formatting, week numbers, and date distance.";

    public int DefaultOrder => 60;
}
