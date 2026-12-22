namespace Moxi.Core.Widgets;

/// <summary>
/// Controls where a registered widget appears inside Moxi's expanded notch navigation.
/// Hiding a widget never deletes its data or implicitly enables/disables unrelated user consent.
/// </summary>
public enum WidgetPlacement
{
    Primary,
    More,
    Hidden,
}
