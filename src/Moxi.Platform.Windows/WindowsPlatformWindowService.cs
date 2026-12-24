using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;
using Moxi.Core.Platform;

namespace Moxi.Platform.Windows;

/// <summary>
/// Windows implementation of <see cref="IPlatformWindowService"/> using Win32 monitor enumeration,
/// per-monitor DPI queries, and system display/power event notifications.
/// </summary>
public sealed class WindowsPlatformWindowService : IPlatformWindowService, IDisposable
{
    private bool _disposed;

    public WindowsPlatformWindowService()
    {
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemParameters.StaticPropertyChanged += OnSystemParametersStaticPropertyChanged;
    }

    public event EventHandler? DisplaySettingsChanged;

    public event EventHandler? SystemSuspended;

    public event EventHandler? SystemResumed;

    public event EventHandler? SessionLocked;

    public event EventHandler? SessionUnlocked;

    public event EventHandler? ReducedMotionChanged;

    public IReadOnlyList<DisplayInfo> GetDisplays()
    {
        var results = new List<DisplayInfo>();

        NativeMethods.EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr hMonitor, IntPtr _, ref NativeMethods.RECT _, IntPtr _) =>
            {
                var info = new NativeMethods.MONITORINFOEX
                {
                    Size = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
                    DeviceName = string.Empty,
                };

                if (!NativeMethods.GetMonitorInfoW(hMonitor, ref info))
                {
                    return true;
                }

                double dpiScaleX = 1.0;
                double dpiScaleY = 1.0;
                if (NativeMethods.GetDpiForMonitor(hMonitor, NativeMethods.MDT_EFFECTIVE_DPI, out var dpiX, out var dpiY) == 0)
                {
                    dpiScaleX = dpiX / 96.0;
                    dpiScaleY = dpiY / 96.0;
                }

                results.Add(new DisplayInfo(
                    DeviceName: info.DeviceName,
                    IsPrimary: (info.Flags & NativeMethods.MONITORINFOF_PRIMARY) != 0,
                    Width: info.Monitor.Right - info.Monitor.Left,
                    Height: info.Monitor.Bottom - info.Monitor.Top,
                    DpiScaleX: dpiScaleX,
                    DpiScaleY: dpiScaleY,
                    BoundsLeft: info.Monitor.Left,
                    BoundsTop: info.Monitor.Top,
                    WorkLeft: info.WorkArea.Left,
                    WorkTop: info.WorkArea.Top,
                    WorkWidth: info.WorkArea.Right - info.WorkArea.Left,
                    WorkHeight: info.WorkArea.Bottom - info.WorkArea.Top));

                return true;
            },
            IntPtr.Zero);

        if (results.Count == 0)
        {
            results.Add(new DisplayInfo(
                DeviceName: "PRIMARY",
                IsPrimary: true,
                Width: SystemParameters.PrimaryScreenWidth,
                Height: SystemParameters.PrimaryScreenHeight,
                DpiScaleX: 1.0,
                DpiScaleY: 1.0));
        }

        return results;
    }

    public bool ShouldReduceMotion() => !SystemParameters.ClientAreaAnimation;

    /// <summary>
    /// Returns the device name of the monitor currently containing the pointer, or <c>null</c> if unavailable.
    /// Used on new user interactions to avoid continuous monitor tracking.
    /// </summary>
    public static string? GetActiveMonitorDeviceName()
    {
        if (!NativeMethods.GetCursorPos(out var pt))
        {
            return null;
        }

        var hMon = NativeMethods.MonitorFromPoint(pt, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero)
        {
            return null;
        }

        var info = new NativeMethods.MONITORINFOEX
        {
            Size = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
            DeviceName = string.Empty,
        };

        return NativeMethods.GetMonitorInfoW(hMon, ref info) ? info.DeviceName : null;
    }

    public static bool TryGetWindowPhysicalRect(Window window, out int left, out int top, out int width, out int height)
    {
        ArgumentNullException.ThrowIfNull(window);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd != IntPtr.Zero && NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            left = rect.Left;
            top = rect.Top;
            width = Math.Max(1, rect.Right - rect.Left);
            height = Math.Max(1, rect.Bottom - rect.Top);
            return true;
        }

        left = 0;
        top = 0;
        width = 0;
        height = 0;
        return false;
    }

    public static string? GetMonitorDeviceNameForWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return null;
        }

        var hMon = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero)
        {
            return null;
        }

        var info = new NativeMethods.MONITORINFOEX
        {
            Size = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
            DeviceName = string.Empty,
        };

        return NativeMethods.GetMonitorInfoW(hMon, ref info) ? info.DeviceName : null;
    }

    public static bool SetWindowPositionPhysical(Window window, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(window);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        return NativeMethods.SetWindowPos(
            hwnd,
            IntPtr.Zero,
            x,
            y,
            width,
            height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
    }

    public static uint RegisterTaskbarCreatedMessage() =>
        NativeMethods.RegisterWindowMessageW("TaskbarCreated");

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemParameters.StaticPropertyChanged -= OnSystemParametersStaticPropertyChanged;
        _disposed = true;
    }

    private void OnSystemParametersStaticPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_disposed && string.Equals(e.PropertyName, nameof(SystemParameters.ClientAreaAnimation), StringComparison.Ordinal))
        {
            ReducedMotionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        DisplaySettingsChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            SystemSuspended?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Mode == PowerModes.Resume)
        {
            SystemResumed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock)
        {
            SessionLocked?.Invoke(this, EventArgs.Empty);
        }
        else if (e.Reason == SessionSwitchReason.SessionUnlock)
        {
            SessionUnlocked?.Invoke(this, EventArgs.Empty);
        }
    }
}
