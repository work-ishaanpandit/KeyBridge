using System;
using System.Collections.Generic;
using System.Linq;

namespace KeyBridge.Models;

public readonly record struct KeyChord(bool Ctrl, bool Alt, bool Shift, bool Win, int VirtualKey)
{
    public bool IsValid => VirtualKey != 0 && (Ctrl || Alt || Shift || Win || IsFunctionKey(VirtualKey));

    public static bool IsFunctionKey(int vk) => vk is >= 0x70 and <= 0x7B;

    public string ToDisplayString()
    {
        if (VirtualKey == 0) return string.Empty;
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        parts.Add(ShortcutHelper.VirtualKeyToLabel(VirtualKey));
        return string.Join(" + ", parts);
    }

    public List<string> ToKeycapList()
    {
        var parts = new List<string>(5);
        if (Ctrl) parts.Add("Ctrl");
        if (Alt) parts.Add("Alt");
        if (Shift) parts.Add("Shift");
        if (Win) parts.Add("Win");
        if (VirtualKey != 0) parts.Add(ShortcutHelper.VirtualKeyToLabel(VirtualKey));
        return parts;
    }
}

public static class ShortcutHelper
{
    private static readonly Dictionary<string, int> LabelToVk = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20,
        ["Enter"] = 0x0D,
        ["Tab"] = 0x09,
        ["Esc"] = 0x1B,
        ["Escape"] = 0x1B,
        ["Backspace"] = 0x08,
        ["Delete"] = 0x2E,
        ["Del"] = 0x2E,
        ["Insert"] = 0x2D,
        ["Home"] = 0x24,
        ["End"] = 0x23,
        ["PageUp"] = 0x21,
        ["PageDown"] = 0x22,
        ["Left"] = 0x25,
        ["Up"] = 0x26,
        ["Right"] = 0x27,
        ["Down"] = 0x28,
        ["["] = 0xDB,
        ["]"] = 0xDD,
        ["\\"] = 0xDC,
        [";"] = 0xBA,
        ["'"] = 0xDE,
        [","] = 0xBC,
        ["."] = 0xBE,
        ["/"] = 0xBF,
        ["-"] = 0xBD,
        ["="] = 0xBB,
        ["`"] = 0xC0,
    };

    static ShortcutHelper()
    {
        for (int i = 0; i < 26; i++)
        {
            LabelToVk[((char)('A' + i)).ToString()] = 0x41 + i;
        }
        for (int i = 0; i <= 9; i++)
        {
            LabelToVk[i.ToString()] = 0x30 + i;
        }
        for (int i = 1; i <= 12; i++)
        {
            LabelToVk[$"F{i}"] = 0x6F + i;
        }
    }

    public static string VirtualKeyToLabel(int vk)
    {
        if (vk is >= 0x41 and <= 0x5A) return ((char)vk).ToString();
        if (vk is >= 0x30 and <= 0x39) return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x7B) return $"F{vk - 0x6F}";
        return vk switch
        {
            0x20 => "Space",
            0x0D => "Enter",
            0x09 => "Tab",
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
            0xDB => "[",
            0xDD => "]",
            0xDC => "\\",
            0xBA => ";",
            0xDE => "'",
            0xBC => ",",
            0xBE => ".",
            0xBF => "/",
            0xBD => "-",
            0xBB => "=",
            0xC0 => "`",
            _ => $"VK_{vk:X2}"
        };
    }

    public static bool IsModifierVk(int vk) =>
        vk is 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C or 0x10 or 0x11 or 0x12;

    public static bool TryParse(string? shortcutText, out KeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(shortcutText)) return false;

        bool ctrl = false, alt = false, shift = false, win = false;
        int vk = 0;

        foreach (var raw in shortcutText.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("Ctrl", StringComparison.OrdinalIgnoreCase) || raw.Equals("Control", StringComparison.OrdinalIgnoreCase))
            {
                ctrl = true;
            }
            else if (raw.Equals("Alt", StringComparison.OrdinalIgnoreCase) || raw.Equals("Option", StringComparison.OrdinalIgnoreCase))
            {
                alt = true;
            }
            else if (raw.Equals("Shift", StringComparison.OrdinalIgnoreCase))
            {
                shift = true;
            }
            else if (raw.Equals("Win", StringComparison.OrdinalIgnoreCase) || raw.Equals("Cmd", StringComparison.OrdinalIgnoreCase) || raw.Equals("Super", StringComparison.OrdinalIgnoreCase))
            {
                win = true;
            }
            else if (LabelToVk.TryGetValue(raw, out int parsedVk))
            {
                vk = parsedVk;
            }
            else
            {
                return false;
            }
        }

        chord = new KeyChord(ctrl, alt, shift, win, vk);
        return chord.IsValid;
    }

    public static string Normalize(string? shortcutText) =>
        TryParse(shortcutText, out var chord) ? chord.ToDisplayString() : string.Empty;

    public static string? GetSystemShortcutWarning(KeyChord chord)
    {
        var label = chord.ToDisplayString();
        return label switch
        {
            "Ctrl + Alt + Delete" => "Ctrl + Alt + Delete is reserved by Windows Security (SAS) and cannot be intercepted.",
            "Win + L" => "Win + L is intercepted by Windows Lock Screen and may lock your PC.",
            "Ctrl + Shift + Esc" => "Ctrl + Shift + Esc opens Windows Task Manager.",
            "Alt + Tab" or "Alt + Shift + Tab" => "Alt + Tab switches windows on Windows and apps on iPadOS.",
            "Alt + F4" => "Alt + F4 closes active windows on Windows.",
            "Win + Space" => "Win + Space (Cmd + Space) opens Spotlight on iPadOS or switches input language on Windows.",
            "Ctrl + Alt + Tab" => "Ctrl + Alt + Tab opens the Windows Task Switcher.",
            _ when !chord.Ctrl && !chord.Alt && !chord.Win && KeyChord.IsFunctionKey(chord.VirtualKey)
                => "Single function keys without modifiers may conflict with app shortcuts.",
            _ => null
        };
    }
}
