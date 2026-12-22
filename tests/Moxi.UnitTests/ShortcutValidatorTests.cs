using Moxi.Core.Shortcuts;
using Xunit;

namespace Moxi.UnitTests;

public sealed class ShortcutValidatorTests
{
    [Fact]
    public void DefaultShortcuts_HaveExpectedAssignments()
    {
        var defaults = ShortcutSettings.CreateDefault();
        Assert.Equal(ShortcutGesture.DefaultToggleExpand, defaults.GetBinding(ShortcutAction.ToggleExpand).Gesture);
        Assert.Null(defaults.GetBinding(ShortcutAction.ToggleVisibility).Gesture);
        Assert.Null(defaults.GetBinding(ShortcutAction.TogglePin).Gesture);
        Assert.Null(defaults.GetBinding(ShortcutAction.OpenSettings).Gesture);
    }

    [Theory]
    [InlineData(ShortcutModifiers.None, 0x41u)] // plain 'A'
    [InlineData(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x2Eu)] // Ctrl+Alt+Del
    [InlineData(ShortcutModifiers.Alt, 0x09u)] // Alt+Tab
    [InlineData(ShortcutModifiers.Alt, 0x73u)] // Alt+F4
    [InlineData(ShortcutModifiers.Win, 0x4Cu)] // Win+L
    [InlineData(ShortcutModifiers.Control | ShortcutModifiers.Shift, 0x1Bu)] // Ctrl+Shift+Esc
    [InlineData(ShortcutModifiers.Control, 0x43u)] // Ctrl+C
    [InlineData(ShortcutModifiers.Control, 0x10u)] // modifier-only Shift
    [InlineData(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0xFFu)] // unsupported VK
    public void ValidateGesture_RejectsUnsafeOrInvalidCombinations(ShortcutModifiers mods, uint vk)
    {
        var result = ShortcutValidator.ValidateGesture(new ShortcutGesture(mods, vk));
        Assert.False(result.IsValid);
        Assert.False(string.IsNullOrEmpty(result.ErrorMessage));
    }

    [Fact]
    public void ValidateBinding_RejectsDuplicateAssignments()
    {
        var defaults = ShortcutSettings.CreateDefault();
        var duplicate = ShortcutValidator.ValidateBinding(
            ShortcutAction.TogglePin,
            ShortcutGesture.DefaultToggleExpand,
            defaults);

        Assert.False(duplicate.IsValid);
        Assert.Contains("Toggle notch expansion", duplicate.ErrorMessage);
    }

    [Fact]
    public void ValidateBinding_AllowsValidCustomShortcutAndNullClear()
    {
        var defaults = ShortcutSettings.CreateDefault();
        var custom = new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x4D); // Ctrl+Alt+M

        Assert.True(ShortcutValidator.ValidateBinding(ShortcutAction.TogglePin, custom, defaults).IsValid);
        Assert.True(ShortcutValidator.ValidateBinding(ShortcutAction.ToggleExpand, null, defaults).IsValid);
    }

    [Fact]
    public void ShortcutSettings_UsesSequenceEquality()
    {
        var a = ShortcutSettings.CreateDefault();
        var b = ShortcutSettings.CreateDefault();
        var c = a.WithBinding(new ShortcutBinding(ShortcutAction.TogglePin, new ShortcutGesture(ShortcutModifiers.Control | ShortcutModifiers.Alt, 0x50)));

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
    }
}
