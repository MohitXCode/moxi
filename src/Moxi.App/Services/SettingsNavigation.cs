using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Moxi.App.Services;

/// <summary>
/// Attached properties and visual-tree helpers for deterministic search-to-setting navigation.
/// </summary>
public static class SettingsNavigation
{
    public static readonly DependencyProperty SettingIdProperty =
        DependencyProperty.RegisterAttached(
            "SettingId",
            typeof(string),
            typeof(SettingsNavigation),
            new PropertyMetadata(null));

    public static readonly DependencyProperty IsHighlightedProperty =
        DependencyProperty.RegisterAttached(
            "IsHighlighted",
            typeof(bool),
            typeof(SettingsNavigation),
            new PropertyMetadata(false));

    public static string? GetSettingId(DependencyObject obj) => (string?)obj.GetValue(SettingIdProperty);

    public static void SetSettingId(DependencyObject obj, string? value) => obj.SetValue(SettingIdProperty, value);

    public static bool GetIsHighlighted(DependencyObject obj) => (bool)obj.GetValue(IsHighlightedProperty);

    public static void SetIsHighlighted(DependencyObject obj, bool value) => obj.SetValue(IsHighlightedProperty, value);

    public static FrameworkElement? FindDestinationElement(DependencyObject root, string settingId)
    {
        if (string.IsNullOrWhiteSpace(settingId))
        {
            return null;
        }

        if (root is FrameworkElement fe && string.Equals(GetSettingId(fe), settingId, StringComparison.Ordinal))
        {
            return fe;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: Visibility.Collapsed })
            {
                continue;
            }

            var found = FindDestinationElement(child, settingId);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    public static bool FocusDestinationControl(FrameworkElement container)
    {
        ArgumentNullException.ThrowIfNull(container);

        if (container.IsEnabled)
        {
            var target = FindFirstInteractiveControl(container);
            if (target is not null)
            {
                return target.Focus();
            }

            if (!container.Focusable)
            {
                container.Focusable = true;
            }

            return container.Focus();
        }

        // Disabled setting: walk up to the nearest enabled explanatory container without mutating state.
        DependencyObject? current = container;
        while (current is not null)
        {
            if (current is FrameworkElement fe && fe.IsEnabled && fe is not ScrollViewer)
            {
                if (!fe.Focusable)
                {
                    fe.Focusable = true;
                }

                return fe.Focus();
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return false;
    }

    private static UIElement? FindFirstInteractiveControl(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is UIElement { Visibility: Visibility.Visible, IsEnabled: true, Focusable: true } ui
                && IsInteractiveInputControl(ui))
            {
                return ui;
            }

            if (child is UIElement { Visibility: Visibility.Visible })
            {
                var nested = FindFirstInteractiveControl(child);
                if (nested is not null)
                {
                    return nested;
                }
            }
        }

        return null;
    }

    private static bool IsInteractiveInputControl(UIElement element) =>
        element is ToggleButton
            or Slider
            or RadioButton
            or ButtonBase
            or TextBoxBase
            or ComboBox
            or ListBox;
}
