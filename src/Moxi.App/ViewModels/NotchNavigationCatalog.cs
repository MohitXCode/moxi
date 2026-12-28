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
    public const string MoreIconData = "M4,8.5A1.5,1.5 0 1,1 4,11.5A1.5,1.5 0 1,1 4,8.5M10,8.5A1.5,1.5 0 1,1 10,11.5A1.5,1.5 0 1,1 10,8.5M16,8.5A1.5,1.5 0 1,1 16,11.5A1.5,1.5 0 1,1 16,8.5Z";
    public const string PinIconData = "M13.5,3L15,4.5L12.5,7L14.5,10L13.5,11L10,9.5L6.5,13L5.5,12L9,8.5L7.5,5L8.5,4L11.5,6L13.5,3M4,15L7,12L8,13L5,16H4V15Z";
    public const string UnpinIconData = "M3,4L4,3L17,16L16,17L11.5,12.5L6.5,13L5.5,12L8.5,9L7.5,5L8.5,4L11.5,6L13.5,3L15,4.5L12.5,7L14.5,10L13.5,11L12.3,10.5L3,4Z";
    public const string SettingsIconData = "M10,6.5A3.5,3.5 0 1,0 13.5,10A3.5,3.5 0 0,0 10,6.5M10,12A2,2 0 1,1 12,10A2,2 0 0,1 10,12M17.2,11L18.6,12.1L17.4,14.2L15.7,13.6C15.2,14 14.6,14.3 14,14.5L13.6,16.3H11.2L10.8,14.5C10.2,14.3 9.6,14 9.1,13.6L7.4,14.2L6.2,12.1L7.6,11C7.5,10.7 7.5,10.3 7.5,10C7.5,9.7 7.5,9.3 7.6,9L6.2,7.9L7.4,5.8L9.1,6.4C9.6,6 10.2,5.7 10.8,5.5L11.2,3.7H13.6L14,5.5C14.6,5.7 15.2,6 15.7,6.4L17.4,5.8L18.6,7.9L17.2,9C17.3,9.3 17.3,9.7 17.3,10C17.3,10.3 17.3,10.7 17.2,11Z";

    public static readonly IReadOnlyList<NotchNavigationItem> Items =
    [
        new(
            NotchTab.Home,
            WidgetLayoutSettings.HomeWidgetId,
            "Home",
            "Live clock, date, and safe fallback.",
            "Home widget",
            "M3,9.5L10,3.5L17,9.5V16.5A1.5,1.5 0 0,1 15.5,18H12V13H8V18H4.5A1.5,1.5 0 0,1 3,16.5V9.5Z",
            WidgetPlacement.Primary,
            0,
            UsesTallHeight: false,
            SuppressesAutoMediaSwitch: false),
        new(
            NotchTab.Media,
            WidgetLayoutSettings.MediaWidgetId,
            "Media",
            "Control your current media playback.",
            "Media widget",
            "M9,4.5V13.2A2.8,2.8 0 1,1 7.5,10.8V5.5L16,3.5V11.2A2.8,2.8 0 1,1 14.5,8.8V5.6L9,6.9Z",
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
            "M5,3H12.5L16.5,7V16.5A1.5,1.5 0 0,1 15,18H5A1.5,1.5 0 0,1 3.5,16.5V4.5A1.5,1.5 0 0,1 5,3M12,4.5V7.5H15M6.5,10.5H13.5V12H6.5V10.5M6.5,13.5H11V15H6.5V13.5Z",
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
            "M7.5,2H12.5V3.5H7.5V2M10,5.5A6.25,6.25 0 1,1 3.75,11.75A6.25,6.25 0 0,1 10,5.5M10,7A4.75,4.75 0 1,0 14.75,11.75A4.75,4.75 0 0,0 10,7M9.25,8.5H10.75V12.25H9.25V8.5Z",
            WidgetPlacement.Primary,
            30,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
        new(
            NotchTab.Clipboard,
            WidgetLayoutSettings.ClipboardWidgetId,
            "Clipboard",
            "Optional memory-only text history.",
            "Clipboard widget",
            "M7.5,3A2,2 0 0,1 12.5,3H14.5A1.5,1.5 0 0,1 16,4.5V16.5A1.5,1.5 0 0,1 14.5,18H5.5A1.5,1.5 0 0,1 4,16.5V4.5A1.5,1.5 0 0,1 5.5,3H7.5M8.5,3.5A1.5,1.5 0 0,0 11.5,3.5H8.5M6.5,7.5V15.5H13.5V7.5H6.5Z",
            WidgetPlacement.More,
            40,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true,
            RequiresConsent: true),
        new(
            NotchTab.Shelf,
            WidgetLayoutSettings.ShelfWidgetId,
            "File Shelf",
            "Temporary file drop shelf.",
            "File Shelf widget",
            "M3.5,4.5H8.5L10.2,6.2H16.5A1.5,1.5 0 0,1 18,7.7V15.5A1.5,1.5 0 0,1 16.5,17H3.5A1.5,1.5 0 0,1 2,15.5V6A1.5,1.5 0 0,1 3.5,4.5Z",
            WidgetPlacement.More,
            50,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
        new(
            NotchTab.Calendar,
            WidgetLayoutSettings.CalendarWidgetId,
            "Calendar",
            "Monthly calendar with week numbers.",
            "Calendar widget",
            "M6,2.5H7.5V4H12.5V2.5H14V4H15.5A1.5,1.5 0 0,1 17,5.5V16.5A1.5,1.5 0 0,1 15.5,18H4.5A1.5,1.5 0 0,1 3,16.5V5.5A1.5,1.5 0 0,1 4.5,4H6V2.5M4.5,7.5V16.5H15.5V7.5H4.5Z",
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
            "M2.5,11H5.5L7.5,5.5L10.5,15.5L13,9.5L14.5,11H17.5V12.5H13.8L13,11.7L10.5,18L7.5,8.5L6.2,12.5H2.5V11Z",
            WidgetPlacement.More,
            70,
            UsesTallHeight: true,
            SuppressesAutoMediaSwitch: true),
    ];

    private static readonly Dictionary<string, Geometry> CachedGeometries = BuildGeometryCache();
    private static readonly Dictionary<string, NotchNavigationItem> ItemsByWidgetId = BuildWidgetIdMap();

    private static Dictionary<string, NotchNavigationItem> BuildWidgetIdMap()
    {
        var map = new Dictionary<string, NotchNavigationItem>(Items.Count, StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < Items.Count; i++)
        {
            map[Items[i].WidgetId] = Items[i];
        }

        return map;
    }

    public static NotchNavigationItem Get(NotchTab tab) =>
        Items.FirstOrDefault(item => item.Tab == tab) ?? Items[0];

    public static NotchNavigationItem? FindByWidgetId(string widgetId) =>
        !string.IsNullOrEmpty(widgetId) && ItemsByWidgetId.TryGetValue(widgetId, out var item) ? item : null;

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
