using System.Windows;
using System.Windows.Interop;
using Moxi.Core.Platform;

namespace Moxi.Platform.Windows;

/// <summary>
/// Applies Win32 overlay styles and physical-pixel placement to the Moxi notch window.
/// </summary>
public static class OverlayWindowHelper
{
    /// <summary>
    /// Marks the window as a non-activating tool window (hidden from Alt+Tab and non-focus-stealing).
    /// </summary>
    public static void ApplyOverlayStyles(Window window, bool noActivate = true)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var exStyle = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE).ToInt64();
        exStyle |= NativeMethods.WS_EX_TOOLWINDOW;

        if (noActivate)
        {
            exStyle |= NativeMethods.WS_EX_NOACTIVATE;
        }
        else
        {
            exStyle &= ~NativeMethods.WS_EX_NOACTIVATE;
        }

        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GWL_EXSTYLE, new IntPtr(exStyle));
        NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            0,
            0,
            0,
            0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
    }

    /// <summary>
    /// Places the window using physical screen coordinates derived from the selected monitor's DPI scale.
    /// </summary>
    public static void PositionTopCenter(Window window, DisplayInfo monitor, double widthDip, double heightDip)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(monitor);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var widthPx = (int)Math.Round(NotchPlacementCalculator.DipToPhysical(widthDip, monitor.EffectiveDpiScaleX));
        var heightPx = (int)Math.Round(NotchPlacementCalculator.DipToPhysical(heightDip, monitor.EffectiveDpiScaleY));
        var leftPx = (int)Math.Round(monitor.BoundsLeft + ((monitor.Width - widthPx) / 2.0));
        var topPx = (int)Math.Round(monitor.BoundsTop);

        NativeMethods.SetWindowPos(
            handle,
            IntPtr.Zero,
            leftPx,
            topPx,
            widthPx,
            heightPx,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Requests foreground activation for intentional keyboard interaction (e.g., global hotkey).
    /// </summary>
    public static void ActivateForKeyboard(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        ApplyOverlayStyles(window, noActivate: false);
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != IntPtr.Zero)
        {
            NativeMethods.SetForegroundWindow(handle);
        }

        window.Focus();
    }
}
