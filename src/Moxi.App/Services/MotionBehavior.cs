using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Moxi.Core.Motion;

namespace Moxi.App.Services;

/// <summary>
/// Per-window inherited motion preferences and lightweight shared control microinteractions.
/// </summary>
public static class MotionBehavior
{
    private static readonly CubicEase EaseOut = CreateFrozenEaseOut();

    public static readonly DependencyProperty EffectiveModeProperty =
        DependencyProperty.RegisterAttached(
            "EffectiveMode",
            typeof(MotionMode),
            typeof(MotionBehavior),
            new FrameworkPropertyMetadata(
                MotionMode.Full,
                FrameworkPropertyMetadataOptions.Inherits,
                OnEffectiveModeChanged));

    public static readonly DependencyProperty EnablePressScaleProperty =
        DependencyProperty.RegisterAttached(
            "EnablePressScale",
            typeof(bool),
            typeof(MotionBehavior),
            new PropertyMetadata(false, OnEnablePressScaleChanged));

    public static readonly DependencyProperty PressScaleProperty =
        DependencyProperty.RegisterAttached(
            "PressScale",
            typeof(double),
            typeof(MotionBehavior),
            new PropertyMetadata(0.94));

    public static readonly DependencyProperty EnableToggleSlideProperty =
        DependencyProperty.RegisterAttached(
            "EnableToggleSlide",
            typeof(bool),
            typeof(MotionBehavior),
            new PropertyMetadata(false, OnEnableToggleSlideChanged));

    private static readonly DependencyProperty PressHookedProperty =
        DependencyProperty.RegisterAttached("PressHooked", typeof(bool), typeof(MotionBehavior), new PropertyMetadata(false));

    private static readonly DependencyProperty ToggleHookedProperty =
        DependencyProperty.RegisterAttached("ToggleHooked", typeof(bool), typeof(MotionBehavior), new PropertyMetadata(false));

    public static MotionMode GetEffectiveMode(DependencyObject obj) => (MotionMode)obj.GetValue(EffectiveModeProperty);
    public static void SetEffectiveMode(DependencyObject obj, MotionMode value) => obj.SetValue(EffectiveModeProperty, value);

    public static bool GetEnablePressScale(DependencyObject obj) => (bool)obj.GetValue(EnablePressScaleProperty);
    public static void SetEnablePressScale(DependencyObject obj, bool value) => obj.SetValue(EnablePressScaleProperty, value);

    public static double GetPressScale(DependencyObject obj) => (double)obj.GetValue(PressScaleProperty);
    public static void SetPressScale(DependencyObject obj, double value) => obj.SetValue(PressScaleProperty, value);

    public static bool GetEnableToggleSlide(DependencyObject obj) => (bool)obj.GetValue(EnableToggleSlideProperty);
    public static void SetEnableToggleSlide(DependencyObject obj, bool value) => obj.SetValue(EnableToggleSlideProperty, value);

    private static void OnEffectiveModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var newMode = (MotionMode)e.NewValue;
        if (d is ButtonBase btn && GetEnablePressScale(btn))
        {
            ApplyButtonPressVisual(btn, newMode, immediate: newMode == MotionMode.Off);
        }
        else if (d is ToggleButton toggle && GetEnableToggleSlide(toggle))
        {
            ApplyToggleVisual(toggle, newMode, immediate: true);
        }
    }

    private static void OnEnablePressScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase btn || !(bool)e.NewValue || (bool)btn.GetValue(PressHookedProperty))
        {
            return;
        }

        btn.SetValue(PressHookedProperty, true);
        var descriptor = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));
        void OnIsPressedChanged(object? _, EventArgs __) =>
            ApplyButtonPressVisual(btn, GetEffectiveMode(btn), immediate: false);

        btn.Loaded += (_, _) =>
        {
            descriptor?.RemoveValueChanged(btn, OnIsPressedChanged);
            descriptor?.AddValueChanged(btn, OnIsPressedChanged);
            ApplyButtonPressVisual(btn, GetEffectiveMode(btn), immediate: true);
        };
        btn.Unloaded += (_, _) =>
        {
            descriptor?.RemoveValueChanged(btn, OnIsPressedChanged);
            ApplyButtonPressVisual(btn, MotionMode.Off, immediate: true);
        };

        if (btn.IsLoaded)
        {
            descriptor?.AddValueChanged(btn, OnIsPressedChanged);
        }
    }

    private static void OnEnableToggleSlideChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ToggleButton toggle || !(bool)e.NewValue || (bool)toggle.GetValue(ToggleHookedProperty))
        {
            return;
        }

        toggle.SetValue(ToggleHookedProperty, true);
        void OnCheckedChanged(object _, RoutedEventArgs __) =>
            ApplyToggleVisual(toggle, GetEffectiveMode(toggle), immediate: false);

        toggle.Checked += OnCheckedChanged;
        toggle.Unchecked += OnCheckedChanged;
        toggle.Loaded += (_, _) => ApplyToggleVisual(toggle, GetEffectiveMode(toggle), immediate: true);
        toggle.Unloaded += (_, _) => ApplyToggleVisual(toggle, MotionMode.Off, immediate: true);
    }

    public static void ApplyButtonPressVisual(ButtonBase btn, MotionMode mode, bool immediate)
    {
        if (btn.Template?.FindName("BdScale", btn) is not ScaleTransform scale)
        {
            return;
        }

        if (immediate || mode == MotionMode.Off || !btn.IsVisible)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            return;
        }

        var pressed = btn.IsPressed;
        var baseScale = GetPressScale(btn);
        var targetScale = pressed
            ? (mode == MotionMode.Subtle ? 1.0 - ((1.0 - baseScale) * 0.5) : baseScale)
            : 1.0;
        var baseMs = pressed ? MotionTokens.ButtonPressMs : MotionTokens.ButtonReleaseMs;
        var durationMs = MotionTokens.ResolveDurationMs(baseMs, mode);
        var duration = TimeSpan.FromMilliseconds(durationMs);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(targetScale, duration) { EasingFunction = EaseOut });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(targetScale, duration) { EasingFunction = EaseOut });
    }

    public static void ApplyToggleVisual(ToggleButton toggle, MotionMode mode, bool immediate)
    {
        if (toggle.Template?.FindName("ThumbTransform", toggle) is not TranslateTransform tt)
        {
            return;
        }

        var targetX = toggle.IsChecked == true ? 16.0 : 0.0;
        if (immediate || mode == MotionMode.Off || !toggle.IsVisible)
        {
            tt.BeginAnimation(TranslateTransform.XProperty, null);
            tt.X = targetX;
            return;
        }

        var durationMs = MotionTokens.ResolveDurationMs(MotionTokens.NavSelectionMs, mode);
        tt.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = EaseOut });
    }

    private static CubicEase CreateFrozenEaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }
}
