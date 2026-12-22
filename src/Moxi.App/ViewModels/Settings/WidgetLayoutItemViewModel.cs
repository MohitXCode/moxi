using CommunityToolkit.Mvvm.ComponentModel;
using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Presentation row model for a single widget inside the Widgets Settings page and live preview.
/// </summary>
public sealed partial class WidgetLayoutItemViewModel : ObservableObject
{
    public WidgetLayoutItemViewModel(
        string widgetId,
        string displayName,
        string description,
        string iconData,
        WidgetPlacement placement,
        bool isHome,
        bool requiresConsent,
        bool isPrimaryFull,
        bool canMoveUp,
        bool canMoveDown)
    {
        WidgetId = widgetId;
        DisplayName = displayName;
        Description = description;
        IconData = iconData;
        Placement = placement;
        IsHome = isHome;
        RequiresConsent = requiresConsent;
        CanHide = !isHome;
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
        CanMoveToPrimary = placement != WidgetPlacement.Primary && !isPrimaryFull;
        CanMoveToMore = !isHome && placement != WidgetPlacement.More;
        CanRestore = placement == WidgetPlacement.Hidden;
        IsInMore = placement == WidgetPlacement.More;
        IsHidden = placement == WidgetPlacement.Hidden;
    }

    public string WidgetId { get; }

    public string DisplayName { get; }

    public string Description { get; }

    public string IconData { get; }

    public WidgetPlacement Placement { get; }

    public bool IsHome { get; }

    public bool RequiresConsent { get; }

    public bool CanHide { get; }

    public bool CanMoveUp { get; }

    public bool CanMoveDown { get; }

    public bool CanMoveToPrimary { get; }

    public bool CanMoveToMore { get; }

    public bool CanRestore { get; }

    public bool IsInMore { get; }

    public bool IsHidden { get; }
}
