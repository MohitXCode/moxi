using Moxi.Core.Widgets;

namespace Moxi.Widgets.Clipboard;

/// <summary>
/// Built-in opt-in clipboard history widget descriptor.
/// </summary>
public sealed class ClipboardWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.clipboard";

    public string Id => WidgetId;

    public string DisplayName => "Clipboard";

    public string Description => "Privacy-first, memory-only clipboard history (disabled by default).";

    public int DefaultOrder => 20;
}
