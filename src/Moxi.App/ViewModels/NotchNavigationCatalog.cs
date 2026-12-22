using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels;

public sealed record NotchNavigationItem(
    NotchTab Tab,
    string WidgetId,
    string DisplayName,
    string AccessibleName,
    WidgetPlacement Placement,
    int Order,
    bool UsesTallHeight,
    bool SuppressesAutoMediaSwitch);

/// <summary>
/// Centralized metadata mapping <see cref="NotchTab"/> entries to <see cref="WidgetRegistry"/> descriptors
/// and shell presentation rules, avoiding duplicated switch/if chains across MainWindow.
/// </summary>
public static class NotchNavigationCatalog
{
    public static readonly IReadOnlyList<NotchNavigationItem> Items =
    [
        new(NotchTab.Home, "moxi.clock", "Moxi", "Home widget", WidgetPlacement.Primary, 0, UsesTallHeight: false, SuppressesAutoMediaSwitch: false),
        new(NotchTab.Media, "moxi.media", "Media", "Media widget", WidgetPlacement.Primary, 10, UsesTallHeight: false, SuppressesAutoMediaSwitch: false),
        new(NotchTab.Notes, "moxi.notes", "Quick Notes", "Quick Notes widget", WidgetPlacement.Primary, 20, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Timer, "moxi.timer", "Focus", "Focus Timer widget", WidgetPlacement.Primary, 30, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Clipboard, "moxi.clipboard", "Clipboard", "Clipboard widget", WidgetPlacement.More, 40, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Shelf, "moxi.shelf", "File Shelf", "File Shelf widget", WidgetPlacement.More, 50, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Calendar, "moxi.calendar", "Calendar", "Calendar widget", WidgetPlacement.More, 60, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Monitor, "moxi.monitor", "System Monitor", "System Monitor widget", WidgetPlacement.More, 70, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
    ];

    public static NotchNavigationItem Get(NotchTab tab) =>
        Items.FirstOrDefault(item => item.Tab == tab) ?? Items[0];

    public static NotchNavigationItem? FindByWidgetId(string widgetId) =>
        Items.FirstOrDefault(item => string.Equals(item.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<NotchNavigationItem> GetGroup(WidgetLayoutSettings? layout, WidgetPlacement placement, WidgetRegistry? registry = null)
    {
        var normalized = WidgetLayoutValidator.Normalize(layout);
        return normalized.Entries
            .Where(e => e.Placement == placement && (registry is null || registry.FindById(e.WidgetId) is not null))
            .OrderBy(e => e.Order)
            .Select(e => FindByWidgetId(e.WidgetId))
            .Where(item => item is not null)
            .Select(item => item!)
            .ToArray();
    }

    public static IReadOnlyList<NotchNavigationItem> GetOverflowItems(WidgetRegistry? registry = null, WidgetLayoutSettings? layout = null) =>
        GetGroup(layout, WidgetPlacement.More, registry);

    public static bool IsOverflow(NotchTab tab, WidgetLayoutSettings? layout = null) =>
        WidgetLayoutValidator.GetPlacement(layout ?? new WidgetLayoutSettings(), Get(tab).WidgetId) == WidgetPlacement.More;

    public static bool UsesTallHeight(NotchTab tab) => Get(tab).UsesTallHeight;

    public static bool SuppressesAutoMediaSwitch(NotchTab tab) => Get(tab).SuppressesAutoMediaSwitch;
}
