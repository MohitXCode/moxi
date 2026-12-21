using Moxi.Core.Widgets;

namespace Moxi.Widgets.Media;

/// <summary>
/// Built-in media player widget descriptor registered with the Moxi widget registry.
/// </summary>
public sealed class MediaWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.media";

    public string Id => WidgetId;

    public string DisplayName => "Media Player";

    public string Description => "Controls system-wide media playback via Windows GSMTC.";

    public int DefaultOrder => 5;
}
