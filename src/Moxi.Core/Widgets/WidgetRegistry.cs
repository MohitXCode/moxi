namespace Moxi.Core.Widgets;

/// <summary>
/// Thread-safe registry of installed <see cref="IMoxiWidget"/> implementations.
/// </summary>
public sealed class WidgetRegistry
{
    private readonly Dictionary<string, IMoxiWidget> _widgets = new(StringComparer.OrdinalIgnoreCase);

    public WidgetRegistry(IEnumerable<IMoxiWidget> widgets)
    {
        ArgumentNullException.ThrowIfNull(widgets);

        foreach (var widget in widgets)
        {
            ArgumentNullException.ThrowIfNull(widget);
            ArgumentException.ThrowIfNullOrWhiteSpace(widget.Id);

            if (!_widgets.TryAdd(widget.Id, widget))
            {
                throw new InvalidOperationException($"Duplicate widget id '{widget.Id}'.");
            }
        }
    }

    public IReadOnlyList<IMoxiWidget> GetAll() =>
        _widgets.Values
            .OrderBy(static widget => widget.DefaultOrder)
            .ThenBy(static widget => widget.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public IMoxiWidget? FindById(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _widgets.GetValueOrDefault(id);
    }
}
