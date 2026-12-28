using CommunityToolkit.Mvvm.ComponentModel;
using Moxi.Core.Widgets;

namespace Moxi.App.ViewModels.Settings;

/// <summary>
/// Presentation row model for a single widget inside the Widgets Settings page and live preview.
/// </summary>
public sealed partial class WidgetLayoutItemViewModel : ObservableObject
{
    private static readonly string PrimaryFullHelpMessage =
        $"Primary navigation is full ({WidgetLayoutSettings.MaxPrimaryWidgets} of {WidgetLayoutSettings.MaxPrimaryWidgets} positions used). Move a widget to More or Hide first.";
    private const string MoveToPrimaryDefaultHelpMessage = "Move to Primary navigation";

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
        MoveToPrimaryHelpText = isPrimaryFull && placement != WidgetPlacement.Primary
            ? PrimaryFullHelpMessage
            : MoveToPrimaryDefaultHelpMessage;
    }

    public string WidgetId { get; }

    public string DisplayName { get; }

    public string Description { get; }

    public string IconData { get; }

    public WidgetPlacement Placement { get; private set; }

    public bool IsHome { get; }

    public bool RequiresConsent { get; }

    public bool CanHide { get; }

    public bool CanMoveUp { get; private set; }

    public bool CanMoveDown { get; private set; }

    public bool CanMoveToPrimary { get; private set; }

    public bool CanMoveToMore { get; private set; }

    public bool CanRestore { get; private set; }

    public bool IsInMore { get; private set; }

    public bool IsHidden { get; private set; }

    public bool IsMovable => !IsHome;

    public string MoveUpAccessibleName => $"Move {DisplayName} up";

    public string MoveDownAccessibleName => $"Move {DisplayName} down";

    public string MoveToPrimaryAccessibleName => $"Move {DisplayName} to Primary";

    public string MoveToMoreAccessibleName => $"Move {DisplayName} to More";

    public string HideAccessibleName => $"Hide {DisplayName}";

    public string RestoreAccessibleName => $"Restore {DisplayName} to More";

    public string DragHandleAccessibleName => $"Reorder {DisplayName}";

    public string MoveToPrimaryHelpText { get; private set; } = string.Empty;

    internal void UpdatePlacementState(WidgetPlacement placement, bool isPrimaryFull, bool canMoveUp, bool canMoveDown)
    {
        var canMoveToPrimary = placement != WidgetPlacement.Primary && !isPrimaryFull;
        var canMoveToMore = !IsHome && placement != WidgetPlacement.More;
        var canRestore = placement == WidgetPlacement.Hidden;
        var isInMore = placement == WidgetPlacement.More;
        var isHidden = placement == WidgetPlacement.Hidden;

        if (Placement != placement)
        {
            Placement = placement;
            OnPropertyChanged(nameof(Placement));
        }

        if (CanMoveUp != canMoveUp)
        {
            CanMoveUp = canMoveUp;
            OnPropertyChanged(nameof(CanMoveUp));
        }

        if (CanMoveDown != canMoveDown)
        {
            CanMoveDown = canMoveDown;
            OnPropertyChanged(nameof(CanMoveDown));
        }

        if (CanMoveToPrimary != canMoveToPrimary)
        {
            CanMoveToPrimary = canMoveToPrimary;
            OnPropertyChanged(nameof(CanMoveToPrimary));
        }

        if (CanMoveToMore != canMoveToMore)
        {
            CanMoveToMore = canMoveToMore;
            OnPropertyChanged(nameof(CanMoveToMore));
        }

        if (CanRestore != canRestore)
        {
            CanRestore = canRestore;
            OnPropertyChanged(nameof(CanRestore));
        }

        if (IsInMore != isInMore)
        {
            IsInMore = isInMore;
            OnPropertyChanged(nameof(IsInMore));
        }

        if (IsHidden != isHidden)
        {
            IsHidden = isHidden;
            OnPropertyChanged(nameof(IsHidden));
        }

        var nextHelp = isPrimaryFull && placement != WidgetPlacement.Primary
            ? PrimaryFullHelpMessage
            : MoveToPrimaryDefaultHelpMessage;
        if (!string.Equals(MoveToPrimaryHelpText, nextHelp, StringComparison.Ordinal))
        {
            MoveToPrimaryHelpText = nextHelp;
            OnPropertyChanged(nameof(MoveToPrimaryHelpText));
        }
    }
}
