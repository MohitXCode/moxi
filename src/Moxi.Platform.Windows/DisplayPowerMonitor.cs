using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Moxi.Platform.Windows;

/// <summary>
/// Tracks console display power state separately from system suspension via <c>GUID_CONSOLE_DISPLAY_STATE</c>.
/// </summary>
public sealed class DisplayPowerMonitor : IDisposable
{
    private const uint DeviceNotifyWindowHandle = 0x00000000;

    private HwndSource? _source;
    private IntPtr _notificationHandle;
    private bool _disposed;

    public event EventHandler<bool>? DisplayStateChanged;

    public bool IsDisplayOn { get; private set; } = true;

    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || _notificationHandle != IntPtr.Zero)
        {
            return;
        }

        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);

        var guid = NativeMethods.ConsoleDisplayStateGuid;
        _notificationHandle = NativeMethods.RegisterPowerSettingNotification(handle, ref guid, DeviceNotifyWindowHandle);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_notificationHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterPowerSettingNotification(_notificationHandle);
            _notificationHandle = IntPtr.Zero;
        }

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _disposed = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_POWERBROADCAST
            && unchecked((int)wParam.ToInt64()) == NativeMethods.PBT_POWERSETTINGCHANGE
            && lParam != IntPtr.Zero)
        {
            var setting = Marshal.PtrToStructure<NativeMethods.POWERBROADCAST_SETTING>(lParam);
            if (setting.PowerSetting == NativeMethods.ConsoleDisplayStateGuid && setting.DataLength >= 1)
            {
                // 0 = display off, 1 = on, 2 = dimmed
                var nextOn = setting.Data != 0;
                if (IsDisplayOn != nextOn)
                {
                    IsDisplayOn = nextOn;
                    DisplayStateChanged?.Invoke(this, nextOn);
                }
            }
        }

        return IntPtr.Zero;
    }
}
