using Moxi.Core.Widgets;

namespace Moxi.Widgets.Clock;

/// <summary>
/// Minimal built-in clock widget descriptor used to verify the widget registry end-to-end.
/// Full interactive calendar and clock UI is planned for a later milestone.
/// </summary>
public sealed class ClockWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.clock";

    public string Id => WidgetId;

    public string DisplayName => "Clock";

    public string Description => "Displays the current local time in the Moxi notch.";

    public int DefaultOrder => 10;
}
