using StreamStudio.Core.Hotkeys;

namespace StreamStudio.Core.Tests.Hotkeys;

public sealed class HotkeyGestureTests
{
    [Theory]
    [InlineData("Alt+Ctrl+KeyS", "Ctrl+Alt+KeyS", "Ctrl + Alt + S")]
    [InlineData("Win+Shift+F13", "Shift+Win+F13", "Shift + Win + F13")]
    [InlineData("Numpad1", "Numpad1", "Numpad 1")]
    public void ParsesAndFormatsCanonicalOrder(string input, string canonical, string friendly)
    {
        Assert.True(HotkeyGesture.TryParse(input, out var gesture, out var reason), reason);
        Assert.Equal(canonical, gesture.ToCanonicalString());
        Assert.Equal(friendly, gesture.ToFriendlyString());
    }

    [Theory]
    [InlineData("ControlLeft", true)]
    [InlineData("ShiftRight", true)]
    [InlineData("AltLeft", true)]
    [InlineData("MetaLeft", true)]
    [InlineData("OSRight", true)]
    [InlineData("KeyS", false)]
    [InlineData("F13", false)]
    [InlineData(null, false)]
    public void RecognisesModifierOnlyCodes(string? code, bool expected) => Assert.Equal(expected, HotkeyCodes.IsModifierCode(code));

    [Fact]
    public void HasRequiredDomCodeVirtualKeyMappings()
    {
        Assert.Equal(0x41, HotkeyCodes.VirtualKeys["KeyA"]);
        Assert.Equal(0x39, HotkeyCodes.VirtualKeys["Digit9"]);
        Assert.Equal(0x7B, HotkeyCodes.VirtualKeys["F12"]);
        Assert.Equal(0x87, HotkeyCodes.VirtualKeys["F24"]);
        Assert.Equal(0x61, HotkeyCodes.VirtualKeys["Numpad1"]);
        Assert.Equal(0x25, HotkeyCodes.VirtualKeys["ArrowLeft"]);
        Assert.Equal(0xBD, HotkeyCodes.VirtualKeys["Minus"]);
        Assert.Equal(0xC0, HotkeyCodes.VirtualKeys["Backquote"]);
    }

    [Theory]
    [InlineData("KeyA", false, "Add Ctrl, Alt or Win")]
    [InlineData("Shift+KeyA", false, "Shift alone")]
    [InlineData("Ctrl+KeyA", true, null)]
    [InlineData("F13", true, null)]
    [InlineData("Numpad5", true, null)]
    [InlineData("Escape", false, "can't be used")]
    public void ValidatesSafetyRules(string input, bool valid, string? message)
    {
        var actual = HotkeyGesture.TryParse(input, out _, out var reason);
        Assert.Equal(valid, actual);
        if (message is not null) Assert.Contains(message, reason);
    }
}
