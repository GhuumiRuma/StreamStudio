using System.Collections.ObjectModel;
using System.Globalization;

namespace StreamStudio.Core.Hotkeys;

public readonly record struct HotkeyGesture(bool Ctrl, bool Alt, bool Shift, bool Win, string Code)
{
    public bool HasAnyModifier => Ctrl || Alt || Shift || Win;

    public string ToCanonicalString()
    {
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(Code);
        return string.Join('+', parts);
    }

    public string ToFriendlyString()
    {
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(HotkeyCodes.FriendlyName(Code));
        return string.Join(" + ", parts);
    }

    public override string ToString() => ToCanonicalString();

    public static bool TryParse(string? text, out HotkeyGesture gesture, out string? reason)
    {
        gesture = default;
        reason = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            reason = "Press a key to set a shortcut.";
            return false;
        }

        var ctrl = false;
        var alt = false;
        var shift = false;
        var win = false;
        string? code = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var part = raw.Trim();
            if (part.Equals("Control", StringComparison.OrdinalIgnoreCase) || part.Equals("Ctrl", StringComparison.OrdinalIgnoreCase)) ctrl = true;
            else if (part.Equals("Alt", StringComparison.OrdinalIgnoreCase)) alt = true;
            else if (part.Equals("Shift", StringComparison.OrdinalIgnoreCase)) shift = true;
            else if (part.Equals("Win", StringComparison.OrdinalIgnoreCase) || part.Equals("Windows", StringComparison.OrdinalIgnoreCase) || part.Equals("Meta", StringComparison.OrdinalIgnoreCase)) win = true;
            else if (code is null) code = HotkeyCodes.CanonicalCode(part);
            else
            {
                reason = "Use one main key with Ctrl, Alt or Win.";
                return false;
            }
        }

        if (code is null)
        {
            reason = "Add a letter, number, function key or keypad key.";
            return false;
        }

        gesture = new HotkeyGesture(ctrl, alt, shift, win, code);
        return HotkeyValidator.Validate(gesture, out reason);
    }

    public static HotkeyGesture FromEventCode(string code, bool ctrl, bool alt, bool shift, bool win) =>
        new(ctrl, alt, shift, win, HotkeyCodes.CanonicalCode(code) ?? code);
}

public static class HotkeyCodes
{
    private static readonly Dictionary<string, int> Codes = BuildCodes();
    private static readonly Dictionary<string, string> Aliases = BuildAliases();

    public static IReadOnlyDictionary<string, int> VirtualKeys { get; } = new ReadOnlyDictionary<string, int>(Codes);

    public static bool TryGetVirtualKey(string code, out int virtualKey) => Codes.TryGetValue(code, out virtualKey);

    /// <summary>True for KeyboardEvent.code values of modifier keys, which a recorder should wait past rather than treat as the main key.</summary>
    public static bool IsModifierCode(string? code) => code is "ControlLeft" or "ControlRight" or "ShiftLeft" or "ShiftRight" or "AltLeft" or "AltRight"
        or "MetaLeft" or "MetaRight" or "OSLeft" or "OSRight" or "AltGraph" or "Fn" or "FnLock";

    public static string? CanonicalCode(string? codeOrFriendly)
    {
        if (string.IsNullOrWhiteSpace(codeOrFriendly)) return null;
        var compact = codeOrFriendly.Trim().Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (Codes.ContainsKey(compact)) return compact;
        return Aliases.TryGetValue(compact.ToUpperInvariant(), out var code) ? code : null;
    }

    public static string FriendlyName(string code)
    {
        if (code.StartsWith("Key", StringComparison.Ordinal) && code.Length == 4) return code[3].ToString(CultureInfo.InvariantCulture);
        if (code.StartsWith("Digit", StringComparison.Ordinal) && code.Length == 6) return code[5].ToString(CultureInfo.InvariantCulture);
        if (code.StartsWith("Numpad", StringComparison.Ordinal)) return code switch
        {
            "NumpadAdd" => "Numpad +",
            "NumpadSubtract" => "Numpad -",
            "NumpadMultiply" => "Numpad *",
            "NumpadDivide" => "Numpad /",
            "NumpadDecimal" => "Numpad .",
            _ => "Numpad " + code[6..]
        };
        return code switch
        {
            "ArrowUp" => "Up",
            "ArrowDown" => "Down",
            "ArrowLeft" => "Left",
            "ArrowRight" => "Right",
            "PageUp" => "Page Up",
            "PageDown" => "Page Down",
            "Space" => "Space",
            "Minus" => "-",
            "Equal" => "=",
            "BracketLeft" => "[",
            "BracketRight" => "]",
            "Backslash" => "\\",
            "Semicolon" => ";",
            "Quote" => "'",
            "Comma" => ",",
            "Period" => ".",
            "Slash" => "/",
            "Backquote" => "`",
            _ => code
        };
    }

    private static Dictionary<string, int> BuildCodes()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var c = 'A'; c <= 'Z'; c++) map["Key" + c] = c;
        for (var i = 0; i <= 9; i++) map["Digit" + i] = 0x30 + i;
        for (var i = 1; i <= 24; i++) map["F" + i] = 0x70 + i - 1;
        for (var i = 0; i <= 9; i++) map["Numpad" + i] = 0x60 + i;
        map["NumpadMultiply"] = 0x6A; map["NumpadAdd"] = 0x6B; map["NumpadSubtract"] = 0x6D; map["NumpadDecimal"] = 0x6E; map["NumpadDivide"] = 0x6F;
        map["ArrowLeft"] = 0x25; map["ArrowUp"] = 0x26; map["ArrowRight"] = 0x27; map["ArrowDown"] = 0x28;
        map["Home"] = 0x24; map["End"] = 0x23; map["PageUp"] = 0x21; map["PageDown"] = 0x22; map["Insert"] = 0x2D; map["Delete"] = 0x2E; map["Space"] = 0x20;
        map["Escape"] = 0x1B; map["Tab"] = 0x09; map["Enter"] = 0x0D; map["Backspace"] = 0x08; map["CapsLock"] = 0x14; map["PrintScreen"] = 0x2C;
        map["Minus"] = 0xBD; map["Equal"] = 0xBB; map["BracketLeft"] = 0xDB; map["BracketRight"] = 0xDD; map["Backslash"] = 0xDC; map["Semicolon"] = 0xBA; map["Quote"] = 0xDE; map["Comma"] = 0xBC; map["Period"] = 0xBE; map["Slash"] = 0xBF; map["Backquote"] = 0xC0;
        return map;
    }

    private static Dictionary<string, string> BuildAliases()
    {
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in Codes.Keys) aliases[key] = key;
        for (var c = 'A'; c <= 'Z'; c++) aliases[c.ToString()] = "Key" + c;
        for (var i = 0; i <= 9; i++) aliases[i.ToString(CultureInfo.InvariantCulture)] = "Digit" + i;
        aliases["UP"] = "ArrowUp"; aliases["DOWN"] = "ArrowDown"; aliases["LEFT"] = "ArrowLeft"; aliases["RIGHT"] = "ArrowRight";
        aliases["PAGEUP"] = "PageUp"; aliases["PAGEDOWN"] = "PageDown"; aliases["PGUP"] = "PageUp"; aliases["PGDN"] = "PageDown";
        aliases[" "] = "Space"; aliases["SPACEBAR"] = "Space"; aliases["+"] = "NumpadAdd"; aliases["-"] = "Minus"; aliases["="] = "Equal";
        aliases["["] = "BracketLeft"; aliases["]"] = "BracketRight"; aliases["\\"] = "Backslash"; aliases[";"] = "Semicolon"; aliases["'"] = "Quote"; aliases[","] = "Comma"; aliases["."] = "Period"; aliases["/"] = "Slash"; aliases["`"] = "Backquote";
        return aliases;
    }
}

public static class HotkeyValidator
{
    private static readonly HashSet<string> Banned = new(StringComparer.Ordinal) { "Escape", "Tab", "Enter", "Backspace", "CapsLock", "PrintScreen" };

    public static bool Validate(HotkeyGesture gesture, out string? reason)
    {
        reason = null;
        if (!HotkeyCodes.TryGetVirtualKey(gesture.Code, out _))
        {
            reason = "That key can't be used for a global shortcut.";
            return false;
        }

        if (Banned.Contains(gesture.Code))
        {
            reason = "That key can't be used for a global shortcut.";
            return false;
        }

        if (gesture.Code.StartsWith("F", StringComparison.Ordinal) && int.TryParse(gesture.Code[1..], out var f) && f >= 13) return true;
        if (gesture.Code.StartsWith("Numpad", StringComparison.Ordinal)) return true;
        if (gesture.Ctrl || gesture.Alt || gesture.Win) return true;
        reason = gesture.Shift
            ? "Add Ctrl, Alt or Win. Shift alone is too easy to press by mistake."
            : "Add Ctrl, Alt or Win to letter keys so normal typing still works.";
        return false;
    }
}


