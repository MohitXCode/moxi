using System.Runtime.InteropServices;
using Moxi.Core.Behavior;

namespace Moxi.Platform.Windows.Display;

/// <summary>
/// Event-driven fullscreen detector using Win32 <c>SetWinEventHook</c>
/// (<c>EVENT_SYSTEM_FOREGROUND</c> and <c>EVENT_OBJECT_LOCATIONCHANGE</c>).
/// Zero polling, zero screen capture, zero window-title/content inspection, and
/// zero process injection.
/// </summary>
public sealed class WindowsFullscreenService : IFullscreenService
{
    private readonly NativeMethods.WinEventDelegate _callback;
    private IntPtr _foregroundHook;
    private IntPtr _locationHook;
    private nint _ownWindowHandle;
    private string? _targetMonitorDeviceName;
    private bool _isFullscreenActive;
    private bool _disposed;

    public WindowsFullscreenService()
    {
        // Keep delegate rooted so GC never collects it while hooks are active.
        _callback = OnWinEvent;
    }

    public event EventHandler<bool>? FullscreenChanged;

    public bool IsFullscreenActive => _isFullscreenActive;

    public bool Start(string? targetMonitorDeviceName, nint ownWindowHandle)
    {
        if (_disposed)
        {
            return false;
        }

        _targetMonitorDeviceName = targetMonitorDeviceName;
        _ownWindowHandle = ownWindowHandle;

        if (_foregroundHook == IntPtr.Zero)
        {
            _foregroundHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _callback,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        if (_locationHook == IntPtr.Zero)
        {
            _locationHook = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                NativeMethods.EVENT_OBJECT_LOCATIONCHANGE,
                IntPtr.Zero,
                _callback,
                0,
                0,
                NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS);
        }

        if (_foregroundHook == IntPtr.Zero || _locationHook == IntPtr.Zero)
        {
            // Clean up any partial hook installation so no dangling WinEvent hook remains.
            StopMonitoring();
            return false;
        }

        EvaluateCurrentForeground();
        return true;
    }

    public void UpdateTargetMonitor(string? targetMonitorDeviceName)
    {
        _targetMonitorDeviceName = targetMonitorDeviceName;
        if (_foregroundHook != IntPtr.Zero)
        {
            EvaluateCurrentForeground();
        }
    }

    public void StopMonitoring()
    {
        if (_foregroundHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_foregroundHook);
            _foregroundHook = IntPtr.Zero;
        }

        if (_locationHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_locationHook);
            _locationHook = IntPtr.Zero;
        }

        SetState(false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopMonitoring();
        _disposed = true;
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || idObject != 0 || idChild != 0)
        {
            return;
        }

        if (eventType == NativeMethods.EVENT_OBJECT_LOCATIONCHANGE && hwnd != NativeMethods.GetForegroundWindow())
        {
            return;
        }

        EvaluateCurrentForeground();
    }

    private void EvaluateCurrentForeground()
    {
        var fg = NativeMethods.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == _ownWindowHandle || !NativeMethods.IsWindowVisible(fg))
        {
            SetState(false);
            return;
        }

        // Ignore desktop shell windows (Progman / WorkerW / Shell_TrayWnd).
        var className = GetWindowClassName(fg);
        if (className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            SetState(false);
            return;
        }

        if (!NativeMethods.GetWindowRect(fg, out var rect))
        {
            SetState(false);
            return;
        }

        var hMon = NativeMethods.MonitorFromWindow(fg, NativeMethods.MONITOR_DEFAULTTONEAREST);
        if (hMon == IntPtr.Zero)
        {
            SetState(false);
            return;
        }

        var info = new NativeMethods.MONITORINFOEX
        {
            Size = Marshal.SizeOf<NativeMethods.MONITORINFOEX>(),
            DeviceName = string.Empty,
        };
        if (!NativeMethods.GetMonitorInfoW(hMon, ref info))
        {
            SetState(false);
            return;
        }

        // Only suppress when the fullscreen window is on Moxi's own target monitor.
        if (!string.IsNullOrWhiteSpace(_targetMonitorDeviceName)
            && !string.Equals(info.DeviceName, _targetMonitorDeviceName, StringComparison.OrdinalIgnoreCase))
        {
            SetState(false);
            return;
        }

        var coversMonitor = rect.Left <= info.Monitor.Left
            && rect.Top <= info.Monitor.Top
            && rect.Right >= info.Monitor.Right
            && rect.Bottom >= info.Monitor.Bottom;

        if (!coversMonitor)
        {
            SetState(false);
            return;
        }

        // Ordinary maximized windows still retain caption/frame styles and respect taskbar work area.
        var style = NativeMethods.GetWindowLongPtr(fg, NativeMethods.GWL_STYLE).ToInt64();
        var hasFrame = (style & (NativeMethods.WS_CAPTION | NativeMethods.WS_THICKFRAME)) != 0;
        var strictlyLargerThanWorkArea = rect.Bottom > info.WorkArea.Bottom
            || rect.Top < info.WorkArea.Top
            || rect.Left < info.WorkArea.Left
            || rect.Right > info.WorkArea.Right;

        SetState(!hasFrame || strictlyLargerThanWorkArea);
    }

    private void SetState(bool fullscreen)
    {
        if (_isFullscreenActive == fullscreen)
        {
            return;
        }

        _isFullscreenActive = fullscreen;
        FullscreenChanged?.Invoke(this, fullscreen);
    }

    private static string GetWindowClassName(IntPtr hwnd)
    {
        var buffer = new char[64];
        var len = NativeMethods.GetClassNameW(hwnd, buffer, buffer.Length);
        return len > 0 ? new string(buffer, 0, len) : string.Empty;
    }
}
