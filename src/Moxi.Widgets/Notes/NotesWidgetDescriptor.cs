using Moxi.Core.Widgets;

namespace Moxi.Widgets.Notes;

/// <summary>
/// Built-in descriptor for Moxi's local-first, DPAPI-protected Quick Notes widget.
/// </summary>
public sealed class NotesWidgetDescriptor : IMoxiWidget
{
    public const string WidgetId = "moxi.notes";

    public string Id => WidgetId;

    public string DisplayName => "Notes";

    public string Description => "Capture local, encrypted quick notes with debounced autosave.";

    public int DefaultOrder => 40;
}
