using Moxi.Core.Widgets;

namespace Moxi.Widgets.Shelf;

/// <summary>
/// Built-in temporary File Shelf widget descriptor.
/// </summary>
public sealed class ShelfWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.shelf";

    public string Id => WidgetId;

    public string DisplayName => "File Shelf";

    public string Description => "Temporarily holds local file and folder references for quick drag-and-drop.";

    public int DefaultOrder => 30;
}
