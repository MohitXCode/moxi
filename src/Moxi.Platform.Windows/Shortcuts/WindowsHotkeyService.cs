using System.Windows;
using System.Windows.Interop;
using Moxi.Core.Shortcuts;

namespace Moxi.Platform.Windows.Shortcuts;

/// <summary>
/// Transactional multi-action global shortcut service using Win32 <c>RegisterHotKey</c>.
/// Registers candidate gestures under a temporary ID before releasing existing bindings
/// so a conflict or failure never silently destroys a working shortcut.
/// Installs no low-level keyboard hooks and never records arbitrary keystrokes.
/// </summary>
public sealed class WindowsHotkeyService : IShortcutRegistrationService
{
    private const int BaseHotkeyId = 0x4D5800; // "MX" namespace

    private readonly Dictionary<ShortcutAction, int> _activeIds = [];
    private readonly Dictionary<ShortcutAction, ShortcutGesture> _activeGestures = [];
    private readonly Dictionary<ShortcutAction, ShortcutRegistrationStatus> _statuses = [];
    private int _nextTempId = BaseHotkeyId + 0x100;
    private HwndSource? _source;
    private IntPtr _windowHandle;
    private bool _disposed;

    public event EventHandler<ShortcutAction>? ShortcutPressed;

    public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses => _statuses;

    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (_source is not null && _windowHandle == handle)
        {
            return;
        }

        DetachWindow();

        _windowHandle = handle;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(WndProc);
    }

    public void DetachWindow()
    {
        UnregisterAll();

        if (_source is not null)
        {
            _source.RemoveHook(WndProc);
            _source = null;
        }

        _windowHandle = IntPtr.Zero;
    }

    public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding)
    {
        ArgumentNullException.ThrowIfNull(binding);

        if (_disposed || _windowHandle == IntPtr.Zero)
        {
            var status = new ShortcutRegistrationStatus(binding.Action, false, "Shortcut host window is not ready.");
            _statuses[binding.Action] = status;
            return status;
        }

        // Disabled or unassigned: release any existing binding cleanly.
        if (!binding.IsAssigned || binding.Gesture is null)
        {
            UnregisterAction(binding.Action);
            var cleared = new ShortcutRegistrationStatus(binding.Action, false, null);
            _statuses[binding.Action] = cleared;
            return cleared;
        }

        // No-op if already registered with the exact same gesture.
        if (_activeGestures.TryGetValue(binding.Action, out var current) && current == binding.Gesture)
        {
            var same = new ShortcutRegistrationStatus(binding.Action, true, null);
            _statuses[binding.Action] = same;
            return same;
        }

        // Transactional replacement: register candidate under a new unique ID first.
        var candidateId = _nextTempId++;
        var mods = ToNativeModifiers(binding.Gesture.Modifiers) | NativeMethods.MOD_NOREPEAT;
        var registered = NativeMethods.RegisterHotKey(_windowHandle, candidateId, mods, binding.Gesture.VirtualKey);
        if (!registered)
        {
            var conflict = new ShortcutRegistrationStatus(
                binding.Action,
                _activeIds.ContainsKey(binding.Action),
                $"{binding.Gesture.DisplayText} is already in use by another application.");
            _statuses[binding.Action] = conflict;
            return conflict;
        }

        // Candidate succeeded — now safely release previous binding and swap.
        if (_activeIds.TryGetValue(binding.Action, out var previousId))
        {
            NativeMethods.UnregisterHotKey(_windowHandle, previousId);
        }

        _activeIds[binding.Action] = candidateId;
        _activeGestures[binding.Action] = binding.Gesture;

        var ok = new ShortcutRegistrationStatus(binding.Action, true, null);
        _statuses[binding.Action] = ok;
        return ok;
    }

    public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var results = new List<ShortcutRegistrationStatus>(4);
        foreach (ShortcutAction action in Enum.GetValues<ShortcutAction>())
        {
            results.Add(ApplyBinding(settings.GetBinding(action)));
        }

        return results;
    }

    public string GetDisplayGesture(ShortcutAction action) =>
        _activeGestures.TryGetValue(action, out var gesture) ? gesture.DisplayText : string.Empty;

    public void UnregisterAll()
    {
        if (_windowHandle != IntPtr.Zero)
        {
            foreach (var id in _activeIds.Values)
            {
                NativeMethods.UnregisterHotKey(_windowHandle, id);
            }
        }

        _activeIds.Clear();
        _activeGestures.Clear();
        _statuses.Clear();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        DetachWindow();
        _disposed = true;
    }

    private void UnregisterAction(ShortcutAction action)
    {
        if (_activeIds.TryGetValue(action, out var id))
        {
            if (_windowHandle != IntPtr.Zero)
            {
                NativeMethods.UnregisterHotKey(_windowHandle, id);
            }

            _activeIds.Remove(action);
        }

        _activeGestures.Remove(action);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_HOTKEY)
        {
            var id = wParam.ToInt32();
            foreach (var (action, activeId) in _activeIds)
            {
                if (activeId == id)
                {
                    ShortcutPressed?.Invoke(this, action);
                    handled = true;
                    break;
                }
            }
        }

        return IntPtr.Zero;
    }

    private static uint ToNativeModifiers(ShortcutModifiers modifiers)
    {
        uint native = 0;
        if (modifiers.HasFlag(ShortcutModifiers.Alt))
        {
            native |= NativeMethods.MOD_ALT;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Control))
        {
            native |= NativeMethods.MOD_CONTROL;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Shift))
        {
            native |= NativeMethods.MOD_SHIFT;
        }

        if (modifiers.HasFlag(ShortcutModifiers.Win))
        {
            native |= NativeMethods.MOD_WIN;
        }

        return native;
    }
}
