using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Moxi.Core.Shortcuts;

namespace Moxi.Platform.Windows.Shortcuts;

/// <summary>
/// Transactional multi-action global shortcut service using Win32 <c>RegisterHotKey</c>.
/// Allocates bounded IDs strictly within the documented application range (<c>0x0000..0xBFFF</c>),
/// registers candidate gestures under a temporary ID before releasing existing bindings,
/// recycles released IDs safely, and captures Win32 error codes cleanly.
/// Installs no low-level keyboard hooks and never records arbitrary keystrokes.
/// </summary>
public sealed class WindowsHotkeyService : IShortcutRegistrationService
{
    // Microsoft documents application RegisterHotKey IDs in 0x0000 through 0xBFFF.
    public const int MinHotkeyId = 0x4D00;
    public const int MaxHotkeyId = 0x4D7F;
    private const int ErrorHotkeyAlreadyRegistered = 1409;

    private readonly Dictionary<ShortcutAction, int> _activeIds = [];
    private readonly Dictionary<ShortcutAction, ShortcutGesture> _activeGestures = [];
    private readonly Dictionary<ShortcutAction, ShortcutRegistrationStatus> _statuses = [];
    private readonly HashSet<int> _allocatedIds = [];
    private readonly Func<nint, int, uint, uint, (bool Ok, int ErrorCode)> _registerFn;
    private readonly Func<nint, int, bool> _unregisterFn;

    private HwndSource? _source;
    private IntPtr _windowHandle;
    private bool _disposed;

    public WindowsHotkeyService(
        Func<nint, int, uint, uint, (bool Ok, int ErrorCode)>? registerFn = null,
        Func<nint, int, bool>? unregisterFn = null)
    {
        _registerFn = registerFn ?? NativeRegister;
        _unregisterFn = unregisterFn ?? ((h, id) => NativeMethods.UnregisterHotKey(h, id));
    }

    public event EventHandler<ShortcutAction>? ShortcutPressed;

    public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses => _statuses;

    public int ActiveIdCount => _allocatedIds.Count;

    public void AttachWindow(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        AttachHandle(handle, addHook: true);
    }

    /// <summary>
    /// Attaches a raw window handle (primarily for isolated native/test verification).
    /// </summary>
    public void AttachHandle(IntPtr handle, bool addHook = false)
    {
        if (handle == IntPtr.Zero)
        {
            return;
        }

        if (_windowHandle == handle && (!addHook || _source is not null))
        {
            return;
        }

        DetachWindow();

        _windowHandle = handle;
        if (addHook)
        {
            _source = HwndSource.FromHwnd(handle);
            _source?.AddHook(WndProc);
        }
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

        var existingGesture = _activeGestures.TryGetValue(binding.Action, out var active) ? active : null;
        var hasExisting = _activeIds.ContainsKey(binding.Action);

        if (_disposed || _windowHandle == IntPtr.Zero)
        {
            var status = new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: false,
                IsRegistered: hasExisting,
                EffectiveGesture: existingGesture,
                RequestedGesture: binding.Gesture,
                NativeErrorCode: 0,
                ErrorMessage: "Shortcut host window is not ready.");
            _statuses[binding.Action] = status;
            return status;
        }

        // Disabled or unassigned: release any existing binding cleanly.
        if (!binding.IsAssigned || binding.Gesture is null)
        {
            if (!UnregisterAction(binding.Action))
            {
                var unregFail = new ShortcutRegistrationStatus(
                    binding.Action,
                    OperationSucceeded: false,
                    IsRegistered: _activeIds.ContainsKey(binding.Action),
                    EffectiveGesture: existingGesture,
                    RequestedGesture: null,
                    NativeErrorCode: 0,
                    ErrorMessage: "Windows could not unregister the existing shortcut.");
                _statuses[binding.Action] = unregFail;
                return unregFail;
            }

            var cleared = new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: true,
                IsRegistered: false,
                EffectiveGesture: null,
                RequestedGesture: null,
                NativeErrorCode: 0,
                ErrorMessage: null);
            _statuses[binding.Action] = cleared;
            return cleared;
        }

        // No-op if already registered with the exact same gesture.
        if (hasExisting && existingGesture == binding.Gesture)
        {
            var same = new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: true,
                IsRegistered: true,
                EffectiveGesture: existingGesture,
                RequestedGesture: binding.Gesture,
                NativeErrorCode: 0,
                ErrorMessage: null);
            _statuses[binding.Action] = same;
            return same;
        }

        var candidateId = AllocateId();
        if (candidateId < 0)
        {
            var exhausted = new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: false,
                IsRegistered: hasExisting,
                EffectiveGesture: existingGesture,
                RequestedGesture: binding.Gesture,
                NativeErrorCode: 0,
                ErrorMessage: "No available shortcut identifier slots remain.");
            _statuses[binding.Action] = exhausted;
            return exhausted;
        }

        var mods = ToNativeModifiers(binding.Gesture.Modifiers) | NativeMethods.MOD_NOREPEAT;
        var (registered, errorCode) = _registerFn(_windowHandle, candidateId, mods, binding.Gesture.VirtualKey);
        if (!registered)
        {
            _allocatedIds.Remove(candidateId);
            var message = errorCode == ErrorHotkeyAlreadyRegistered
                ? $"{binding.Gesture.DisplayText} is already registered by another application."
                : $"Windows could not register {binding.Gesture.DisplayText} (error {errorCode}).";
            var conflict = new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: false,
                IsRegistered: hasExisting,
                EffectiveGesture: existingGesture,
                RequestedGesture: binding.Gesture,
                NativeErrorCode: errorCode,
                ErrorMessage: message);
            _statuses[binding.Action] = conflict;
            return conflict;
        }

        // Candidate succeeded — safely release previous binding and recycle its ID ONLY if native unregister succeeds.
        if (_activeIds.TryGetValue(binding.Action, out var previousId))
        {
            if (_unregisterFn(_windowHandle, previousId))
            {
                _allocatedIds.Remove(previousId);
            }
            else
            {
                // Previous registration may still be active; keep its ID reserved so it is never recycled
                // and roll back the newly registered candidate to keep bookkeeping consistent.
                var cleanupOk = _unregisterFn(_windowHandle, candidateId);
                if (cleanupOk)
                {
                    _allocatedIds.Remove(candidateId);
                }

                var unregFail = new ShortcutRegistrationStatus(
                    binding.Action,
                    OperationSucceeded: false,
                    IsRegistered: true,
                    EffectiveGesture: existingGesture,
                    RequestedGesture: binding.Gesture,
                    NativeErrorCode: 0,
                    ErrorMessage: "Windows could not release the previous shortcut. The existing binding remains active.");
                _statuses[binding.Action] = unregFail;
                return unregFail;
            }
        }

        _activeIds[binding.Action] = candidateId;
        _activeGestures[binding.Action] = binding.Gesture;

        var ok = new ShortcutRegistrationStatus(
            binding.Action,
            OperationSucceeded: true,
            IsRegistered: true,
            EffectiveGesture: binding.Gesture,
            RequestedGesture: binding.Gesture,
            NativeErrorCode: 0,
            ErrorMessage: null);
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
                _unregisterFn(_windowHandle, id);
            }
        }

        _activeIds.Clear();
        _activeGestures.Clear();
        _statuses.Clear();
        _allocatedIds.Clear();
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

    private int AllocateId()
    {
        for (var id = MinHotkeyId; id <= MaxHotkeyId; id++)
        {
            if (_allocatedIds.Add(id))
            {
                return id;
            }
        }

        return -1;
    }

    private bool UnregisterAction(ShortcutAction action)
    {
        if (_activeIds.TryGetValue(action, out var id))
        {
            if (_windowHandle != IntPtr.Zero && !_unregisterFn(_windowHandle, id))
            {
                // Keep ID reserved when native unregister fails so it cannot be recycled prematurely.
                return false;
            }

            _allocatedIds.Remove(id);
            _activeIds.Remove(action);
        }

        _activeGestures.Remove(action);
        return true;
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

    private static (bool Ok, int ErrorCode) NativeRegister(nint hWnd, int id, uint fsModifiers, uint vk)
    {
        var ok = NativeMethods.RegisterHotKey(hWnd, id, fsModifiers, vk);
        return ok ? (true, 0) : (false, Marshal.GetLastWin32Error());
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
