using Moxi.Core.Widgets;

namespace Moxi.Widgets.Timer;

/// <summary>
/// Built-in descriptor for Moxi's local, Pomodoro-capable Focus Timer widget.
/// </summary>
public sealed class TimerWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.timer";

    public string Id => WidgetId;

    public string DisplayName => "Focus";

    public string Description => "Local focus timer with Pomodoro cycles, break presets, and sleep-safe accuracy.";

    public int DefaultOrder => 50;
}
