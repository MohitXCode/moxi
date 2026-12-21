using Moxi.Core.Widgets;

namespace Moxi.Widgets.Monitoring;

/// <summary>
/// Built-in descriptor for Moxi's lightweight System Monitor widget.
/// </summary>
public sealed class SystemMonitorWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.monitor";

    public string Id => WidgetId;

    public string DisplayName => "System Monitor";

    public string Description => "Lightweight local CPU, physical memory, network, disk, and battery overview.";

    public int DefaultOrder => 70;
}
