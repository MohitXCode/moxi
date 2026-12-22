namespace Moxi.Core.Shortcuts;

/// <summary>
/// Actions that can be bound to global Windows keyboard shortcuts.
/// </summary>
public enum ShortcutAction
{
    ToggleExpand,
    ToggleVisibility,
    TogglePin,
    OpenSettings,
}

/// <summary>
/// Modifier key bitmask matching Win32 <c>RegisterHotKey</c> flags (without <c>MOD_NOREPEAT</c>).
/// </summary>
[Flags]
public enum ShortcutModifiers
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008,
}

/// <summary>
/// Platform-agnostic representation of a global keyboard shortcut gesture.
/// </summary>
public sealed record ShortcutGesture(ShortcutModifiers Modifiers, uint VirtualKey)
{
    public const uint VkSpace = 0x20;

    public static readonly ShortcutGesture DefaultToggleExpand =
        new(ShortcutModifiers.Control | ShortcutModifiers.Alt, VkSpace);

    public IReadOnlyList<string> KeyParts
    {
        get
        {
            var parts = new List<string>(5);
            if (Modifiers.HasFlag(ShortcutModifiers.Control))
            {
                parts.Add("Ctrl");
            }

            if (Modifiers.HasFlag(ShortcutModifiers.Alt))
            {
                parts.Add("Alt");
            }

            if (Modifiers.HasFlag(ShortcutModifiers.Shift))
            {
                parts.Add("Shift");
            }

            if (Modifiers.HasFlag(ShortcutModifiers.Win))
            {
                parts.Add("Win");
            }

            parts.Add(FormatVirtualKey(VirtualKey));
            return parts;
        }
    }

    public string DisplayText => string.Join("+", KeyParts);

    public override string ToString() => DisplayText;

    public static string FormatVirtualKey(uint vk) => vk switch
    {
        0x20 => "Space",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x08 => "Backspace",
        0x2E => "Delete",
        0x2D => "Insert",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x60 and <= 0x69 => $"Num{vk - 0x60}",
        0xBA => ";",
        0xBB => "=",
        0xBC => ",",
        0xBD => "-",
        0xBE => ".",
        0xBF => "/",
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => $"VK_{vk:X2}",
    };
}

/// <summary>
/// Persisted binding for a single <see cref="ShortcutAction"/>.
/// </summary>
public sealed record ShortcutBinding(ShortcutAction Action, ShortcutGesture? Gesture, bool IsEnabled = true)
{
    public bool IsAssigned => Gesture is not null && IsEnabled;
}

/// <summary>
/// Persisted collection of global keyboard shortcut bindings with value-based sequence equality.
/// </summary>
public sealed record ShortcutSettings
{
    public IReadOnlyList<ShortcutBinding> Bindings { get; init; } = CreateDefaultBindings();

    public static ShortcutSettings CreateDefault() => new() { Bindings = CreateDefaultBindings() };

    public static IReadOnlyList<ShortcutBinding> CreateDefaultBindings() =>
    [
        new(ShortcutAction.ToggleExpand, ShortcutGesture.DefaultToggleExpand, IsEnabled: true),
        new(ShortcutAction.ToggleVisibility, null, IsEnabled: true),
        new(ShortcutAction.TogglePin, null, IsEnabled: true),
        new(ShortcutAction.OpenSettings, null, IsEnabled: true),
    ];

    public ShortcutBinding GetBinding(ShortcutAction action) =>
        Bindings.FirstOrDefault(b => b.Action == action) ?? new ShortcutBinding(action, null, IsEnabled: true);

    public ShortcutSettings WithBinding(ShortcutBinding binding)
    {
        var updated = new List<ShortcutBinding>(4);
        foreach (ShortcutAction action in Enum.GetValues<ShortcutAction>())
        {
            updated.Add(action == binding.Action ? binding : GetBinding(action));
        }

        return this with { Bindings = updated };
    }

    public bool Equals(ShortcutSettings? other)
    {
        if (other is null)
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return Bindings.SequenceEqual(other.Bindings);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var binding in Bindings)
        {
            hash.Add(binding);
        }

        return hash.ToHashCode();
    }
}

/// <summary>
/// Validation outcome for a candidate global shortcut binding.
/// </summary>
public sealed record ShortcutValidationResult(bool IsValid, string? ErrorMessage = null)
{
    public static readonly ShortcutValidationResult Ok = new(true);

    public static ShortcutValidationResult Fail(string message) => new(false, message);
}

/// <summary>
/// Conservative validation policy rejecting modifier-only, unmodified printable keys,
/// duplicates, reserved system shortcuts, and unsupported virtual keys.
/// </summary>
public static class ShortcutValidator
{
    public static ShortcutSettings Normalize(ShortcutSettings? settings)
    {
        if (settings?.Bindings is null || settings.Bindings.Count == 0)
        {
            return ShortcutSettings.CreateDefault();
        }

        var normalized = new List<ShortcutBinding>(4);
        foreach (ShortcutAction action in Enum.GetValues<ShortcutAction>())
        {
            var match = settings.Bindings.FirstOrDefault(b => b.Action == action);
            if (match is null)
            {
                normalized.Add(action == ShortcutAction.ToggleExpand
                    ? new ShortcutBinding(action, ShortcutGesture.DefaultToggleExpand, IsEnabled: true)
                    : new ShortcutBinding(action, null, IsEnabled: true));
                continue;
            }

            if (match.Gesture is not null && !ValidateGesture(match.Gesture).IsValid)
            {
                normalized.Add(new ShortcutBinding(action, null, match.IsEnabled));
            }
            else
            {
                normalized.Add(match);
            }
        }

        return new ShortcutSettings { Bindings = normalized };
    }

    public static ShortcutValidationResult ValidateBinding(
        ShortcutAction action,
        ShortcutGesture? gesture,
        ShortcutSettings currentSettings)
    {
        ArgumentNullException.ThrowIfNull(currentSettings);

        if (gesture is null)
        {
            return ShortcutValidationResult.Ok;
        }

        var gestureCheck = ValidateGesture(gesture);
        if (!gestureCheck.IsValid)
        {
            return gestureCheck;
        }

        foreach (var existing in currentSettings.Bindings)
        {
            if (existing.Action == action || existing.Gesture is null)
            {
                continue;
            }

            if (existing.Gesture == gesture)
            {
                return ShortcutValidationResult.Fail(
                    $"Already assigned to {GetActionDisplayName(existing.Action)}.");
            }
        }

        return ShortcutValidationResult.Ok;
    }

    public static ShortcutValidationResult ValidateGesture(ShortcutGesture gesture)
    {
        ArgumentNullException.ThrowIfNull(gesture);

        var vk = gesture.VirtualKey;
        if (vk == 0 || IsModifierVirtualKey(vk))
        {
            return ShortcutValidationResult.Fail("Press a non-modifier key along with a modifier.");
        }

        if (!IsSupportedVirtualKey(vk))
        {
            return ShortcutValidationResult.Fail("This key is not supported as a global shortcut.");
        }

        var hasCtrl = gesture.Modifiers.HasFlag(ShortcutModifiers.Control);
        var hasAlt = gesture.Modifiers.HasFlag(ShortcutModifiers.Alt);
        var hasWin = gesture.Modifiers.HasFlag(ShortcutModifiers.Win);
        var hasShift = gesture.Modifiers.HasFlag(ShortcutModifiers.Shift);

        var isFunctionKey = vk is >= 0x70 and <= 0x87;
        if (!hasCtrl && !hasAlt && !hasWin && !isFunctionKey)
        {
            return ShortcutValidationResult.Fail("Include Ctrl, Alt, or Win (or use a function key F1–F24).");
        }

        // Reject well-known reserved Windows / shell combinations.
        if (hasCtrl && hasAlt && vk == 0x2E) // Ctrl+Alt+Del
        {
            return ShortcutValidationResult.Fail("Ctrl+Alt+Delete is reserved by Windows.");
        }

        if (hasAlt && !hasCtrl && !hasWin && vk is 0x09 or 0x73 or 0x1B or 0x20) // Alt+Tab, Alt+F4, Alt+Esc, Alt+Space
        {
            return ShortcutValidationResult.Fail($"{gesture.DisplayText} is reserved by Windows.");
        }

        if (hasCtrl && hasShift && !hasAlt && !hasWin && vk == 0x1B) // Ctrl+Shift+Esc
        {
            return ShortcutValidationResult.Fail("Ctrl+Shift+Esc is reserved by Windows.");
        }

        if (hasWin && !hasCtrl && !hasAlt && vk is 0x4C or 0x44 or 0x52 or 0x45 or 0x09 or 0x58) // Win+L/D/R/E/Tab/X
        {
            return ShortcutValidationResult.Fail($"{gesture.DisplayText} is reserved by Windows.");
        }

        if (hasCtrl && !hasAlt && !hasWin && !hasShift && vk is 0x43 or 0x56 or 0x58 or 0x5A or 0x59 or 0x41 or 0x53)
        {
            return ShortcutValidationResult.Fail($"{gesture.DisplayText} conflicts with standard editing shortcuts.");
        }

        return ShortcutValidationResult.Ok;
    }

    public static string GetActionDisplayName(ShortcutAction action) => action switch
    {
        ShortcutAction.ToggleExpand => "Toggle notch expansion",
        ShortcutAction.ToggleVisibility => "Show or hide Moxi",
        ShortcutAction.TogglePin => "Toggle pin",
        ShortcutAction.OpenSettings => "Open Settings",
        _ => action.ToString(),
    };

    public static bool IsModifierVirtualKey(uint vk) => vk is
        0x10 or 0x11 or 0x12 or 0x5B or 0x5C or // Shift, Ctrl, Alt, LWin, RWin
        0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5; // Left/Right variants

    private static bool IsSupportedVirtualKey(uint vk) => vk is
        0x20 or 0x09 or 0x0D or 0x08 or 0x2E or 0x2D or 0x24 or 0x23 or 0x21 or 0x22 or
        (>= 0x25 and <= 0x28) or
        (>= 0x30 and <= 0x39) or
        (>= 0x41 and <= 0x5A) or
        (>= 0x60 and <= 0x69) or
        (>= 0x70 and <= 0x87) or
        0xBA or 0xBB or 0xBC or 0xBD or 0xBE or 0xBF or 0xC0 or 0xDB or 0xDC or 0xDD or 0xDE;
}

/// <summary>
/// Runtime registration status for a single shortcut action.
/// Separates requested operation success from whether a previous binding remains active.
/// </summary>
public sealed record ShortcutRegistrationStatus(
    ShortcutAction Action,
    bool OperationSucceeded,
    bool IsRegistered,
    ShortcutGesture? EffectiveGesture = null,
    ShortcutGesture? RequestedGesture = null,
    int NativeErrorCode = 0,
    string? ErrorMessage = null);

/// <summary>
/// Transactional global shortcut registration service.
/// </summary>
public interface IShortcutRegistrationService : IDisposable
{
    event EventHandler<ShortcutAction>? ShortcutPressed;

    IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses { get; }

    ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding);

    IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings);

    string GetDisplayGesture(ShortcutAction action);
}
