using System.Windows.Media;
using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels;

public sealed record NotchNavigationItem(
    NotchTab Tab,
    string WidgetId,
    string DisplayName,
    string Description,
    string AccessibleName,
    string IconData,
    WidgetPlacement Placement,
    int Order,
    bool UsesTallHeight,
    bool SuppressesAutoMediaSwitch,
    bool RequiresConsent = false);

/// <summary>
/// Single authoritative UI-layer catalog mapping <see cref="NotchTab"/> entries to stable widget IDs,
/// shared descriptions, frozen vector geometries, and shell presentation rules.
/// </summary>
public static class NotchNavigationCatalog
{
    public static readonly IReadOnlyList<NotchNavigationItem> Items =
    [
        new(
            NotchTab.Home,
            WidgetLayoutSettings.HomeWidgetId,
            "Home",
            "Live clock, date, and safe fallback.",
            "Home widget",
            "M10,20V14H14V20H19V12H22L12,3L2,12H5V20H10Z",
            WidgetPlacement.Primary,
            0,
            UsesTallHeight: false,
            SuppressesAutoMediaSwitch: false),
        new(
            NotchTab.Media,
            WidgetLayoutSettings.MediaWidgetId,
            "Media",
            "System-wide playback via Windows GSMTC.",
            "Media widget",
            "M12,3V13.55A4,4 0 1,0 14,17V7H18V3H12Z",
            WidgetPlacement.Primary,
            10,
            UsesTallHeight: false,
            SuppressesAutoMediaSwitch: false),
        new(
            NotchTab.Notes,
            WidgetLayoutSettings.NotesWidgetId,
            "Quick Notes",
            "Encrypted local notes with autosave.",
            "Quick Notes widget",
            "M14,2H6A2,2 0 0,0 4,4V20A2,2 0 0,0 6,22H18A2,2 0 0,0 20,20V8L14,2M18,20H6V4H13V9H18V20M8,12H16V14H8V12M8,16H13V18H8V16Z",
            WidgetPlacement.Primary,
            20,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
        new(
            NotchTab.Timer,
            WidgetLayoutSettings.TimerWidgetId,
            "Focus Timer",
            "Pomodoro timer with background alerts.",
            "Focus Timer widget",
            "M12,20A7,7 0 0,1 5,13A7,7 0 0,1 12,6A7,7 0 0,1 19,13A7,7 0 0,1 12,20M11,14H13V8H11M15,1H9V3H15V1Z",
            WidgetPlacement.Primary,
            30,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
        new(
            NotchTab.Clipboard,
            WidgetLayoutSettings.ClipboardWidgetId,
            "Clipboard",
            "Opt-in memory-only text history.",
            "Clipboard widget",
            "M19,3H14.82C14.4,1.84 13.3,1 12,1C10.7,1 9.6,1.84 9.18,3H5A2,2 0 0,0 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5A2,2 0 0,0 19,3M12,3A1,1 0 0,1 13,4A1,1 0 0,1 12,5A1,1 0 0,1 11,4A1,1 0 0,1 12,3M7,7H17V5H19V19H5V5H7V7Z",
            WidgetPlacement.More,
            40,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true,
            RequiresConsent: true),
        new(
            NotchTab.Shelf,
            WidgetLayoutSettings.ShelfWidgetId,
            "File Shelf",
            "Temporary memory-only file references.",
            "File Shelf widget",
            "M10,4H4C2.89,4 2,4.89 2,6V18A2,2 0 0,0 4,20H20A2,2 0 0,0 22,18V8C22,6.89 21.1,6 20,6H12L10,4Z",
            WidgetPlacement.More,
            50,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
        new(
            NotchTab.Calendar,
            WidgetLayoutSettings.CalendarWidgetId,
            "Calendar",
            "Offline monthly grid with week numbers.",
            "Calendar widget",
            "M19,19H5V8H19M16,1V3H8V1H6V3H5C3.89,3 3,3.89 3,5V19A2,2 0 0,0 5,21H19A2,2 0 0,0 21,19V5C21,3.89 20.1,3 19,3H18V1",
            WidgetPlacement.More,
            60,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
        new(
            NotchTab.Monitor,
            WidgetLayoutSettings.MonitorWidgetId,
            "System Monitor",
            "Live CPU, memory, network, and disk.",
            "System Monitor widget",
            "M3,13H6L8,6L12,18L15,11L17,13H21V15H16L15,14L12,21L8,9L7,15H3V13Z",
            WidgetPlacement.More,
            70,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
    ];

    private static readonly Dictionary<string, Geometry> CachedGeometries = BuildGeometryCache();

    public static NotchNavigationItem Get(NotchTab tab) =>
        Items.FirstOrDefault(item => item.Tab == tab) ?? Items[0];

    public static NotchNavigationItem? FindByWidgetId(string widgetId) =>
        Items.FirstOrDefault(item => string.Equals(item.WidgetId, widgetId, StringComparison.OrdinalIgnoreCase));

    public static Geometry GetFrozenIconGeometry(string widgetId) =>
        CachedGeometries.TryGetValue(widgetId, out var geom)
            ? geom
            : CachedGeometries[WidgetLayoutSettings.HomeWidgetId];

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

    private static Dictionary<string, Geometry> BuildGeometryCache()
    {
        var map = new Dictionary<string, Geometry>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            var geom = Geometry.Parse(item.IconData);
            geom.Freeze();
            map[item.WidgetId] = geom;
        }

        return map;
    }
}
