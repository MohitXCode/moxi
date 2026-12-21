using System.Windows;
using System.Windows.Interop;

namespace Moxi.Platform.Windows;

/// <summary>
/// Registers a single global keyboard shortcut (<c>Ctrl+Alt+Space</c>) via Win32 <c>RegisterHotKey</c>.
/// Fails gracefully if another application already owns the shortcut.
/// </summary>
public sealed class GlobalHotkeyService : IDisposable
{
    private const int HotkeyId = 0x4D58; // "MX"

    private HwndSource? _source;
    private IntPtr _windowHandle;
    private bool _isRegistered;
    private bool _disposed;

    public event EventHandler? HotkeyPressed;

    public bool IsRegistered => _isRegistered;

    public string DisplayGesture { get; } = "Ctrl+Alt+Space";

    public bool Register(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return false;
        }

        Unregister();

        _windowHandle = handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);

        _isRegistered = NativeMethods.RegisterHotKey(
            handle,
            HotkeyId,
            NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT,
            NativeMethods.VK_SPACE);

        return _isRegistered;
    }

    public void Unregister()
    {
        if (_isRegistered && _windowHandle != IntPtr.Zero)
        {
            NativeMethods.UnregisterHotKey(_windowHandle, HotkeyId);
            _isRegistered = false;
        }

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _windowHandle = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        Unregister();
        _disposed = true;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
        {
            HotkeyPressed?.Invoke(this, EventArgs.Empty);
            handled = true;
        }

        return IntPtr.Zero;
    }
}
