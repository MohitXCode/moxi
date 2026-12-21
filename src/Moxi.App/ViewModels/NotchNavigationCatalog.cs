using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels;

public enum WidgetPlacement
{
    Primary,
    Overflow,
}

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
        new(NotchTab.Clipboard, "moxi.clipboard", "Clipboard", "Clipboard widget", WidgetPlacement.Overflow, 40, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Shelf, "moxi.shelf", "File Shelf", "File Shelf widget", WidgetPlacement.Overflow, 50, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Calendar, "moxi.calendar", "Calendar", "Calendar widget", WidgetPlacement.Overflow, 60, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
        new(NotchTab.Monitor, "moxi.monitor", "System Monitor", "System Monitor widget", WidgetPlacement.Overflow, 70, UsesTallHeight: true, SuppressesAutoMediaSwitch: true),
    ];

    public static NotchNavigationItem Get(NotchTab tab) =>
        Items.FirstOrDefault(item => item.Tab == tab) ?? Items[0];

    public static IReadOnlyList<NotchNavigationItem> GetOverflowItems(WidgetRegistry? registry = null) =>
        Items
            .Where(item => item.Placement == WidgetPlacement.Overflow
                && (registry is null || registry.FindById(item.WidgetId) is not null))
            .OrderBy(static item => item.Order)
            .ToArray();

    public static bool IsOverflow(NotchTab tab) => Get(tab).Placement == WidgetPlacement.Overflow;

    public static bool UsesTallHeight(NotchTab tab) => Get(tab).UsesTallHeight;

    public static bool SuppressesAutoMediaSwitch(NotchTab tab) => Get(tab).SuppressesAutoMediaSwitch;
}
