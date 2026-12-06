using System.Collections.Generic;

namespace KeyBridge.Services;

public static class HidKeymap
{
    /// <summary>
    /// Standard USB HID 1.11 Report Descriptor combining:
    /// - Report ID 1: 8-byte Keyboard Input (modifiers + reserved + 6 keycodes) + 1-byte LED Output
    /// - Report ID 2: 1-byte Consumer Control Input (Vol+, Vol-, Mute, Play/Pause, Next, Prev, Stop)
    /// </summary>
    public static readonly byte[] ReportMapDescriptor =
    [
        // Collection 1: Keyboard (Report ID 1)
        0x05, 0x01, // Usage Page (Generic Desktop Ctrls)
        0x09, 0x06, // Usage (Keyboard)
        0xA1, 0x01, // Collection (Application)
        0x85, 0x01, //   Report ID (1)
        0x05, 0x07, //   Usage Page (Kbrd/Keypad)
        0x19, 0xE0, //   Usage Minimum (0xE0 - Left Control)
        0x29, 0xE7, //   Usage Maximum (0xE7 - Right GUI)
        0x15, 0x00, //   Logical Minimum (0)
        0x25, 0x01, //   Logical Maximum (1)
        0x75, 0x01, //   Report Size (1)
        0x95, 0x08, //   Report Count (8)
        0x81, 0x02, //   Input (Data,Var,Abs)
        0x95, 0x01, //   Report Count (1)
        0x75, 0x08, //   Report Size (8)
        0x81, 0x01, //   Input (Const,Array,Abs)
        0x95, 0x05, //   Report Count (5)
        0x75, 0x01, //   Report Size (1)
        0x05, 0x08, //   Usage Page (LEDs)
        0x19, 0x01, //   Usage Minimum (Num Lock)
        0x29, 0x05, //   Usage Maximum (Kana)
        0x91, 0x02, //   Output (Data,Var,Abs)
        0x95, 0x01, //   Report Count (1)
        0x75, 0x03, //   Report Size (3)
        0x91, 0x01, //   Output (Const,Array,Abs)
        0x95, 0x06, //   Report Count (6)
        0x75, 0x08, //   Report Size (8)
        0x15, 0x00, //   Logical Minimum (0)
        0x25, 0x65, //   Logical Maximum (101)
        0x05, 0x07, //   Usage Page (Kbrd/Keypad)
        0x19, 0x00, //   Usage Minimum (0x00)
        0x29, 0x65, //   Usage Maximum (0x65)
        0x81, 0x00, //   Input (Data,Array,Abs)
        0xC0,       // End Collection

        // Collection 2: Consumer Control / Multimedia (Report ID 2)
        0x05, 0x0C, // Usage Page (Consumer)
        0x09, 0x01, // Usage (Consumer Control)
        0xA1, 0x01, // Collection (Application)
        0x85, 0x02, //   Report ID (2)
        0x15, 0x00, //   Logical Minimum (0)
        0x25, 0x01, //   Logical Maximum (1)
        0x75, 0x01, //   Report Size (1)
        0x95, 0x07, //   Report Count (7)
        0x09, 0xE9, //   Usage (Volume Increment)    - bit 0
        0x09, 0xEA, //   Usage (Volume Decrement)    - bit 1
        0x09, 0xE2, //   Usage (Mute)                - bit 2
        0x09, 0xCD, //   Usage (Play/Pause)          - bit 3
        0x09, 0xB5, //   Usage (Scan Next Track)     - bit 4
        0x09, 0xB6, //   Usage (Scan Previous Track) - bit 5
        0x09, 0xB7, //   Usage (Stop)                - bit 6
        0x81, 0x02, //   Input (Data,Var,Abs)
        0x95, 0x01, //   Report Count (1)
        0x75, 0x01, //   Report Size (1)
        0x81, 0x01, //   Input (Const,Array,Abs) - 1 bit padding
        0xC0        // End Collection
    ];

    public static readonly IReadOnlyDictionary<int, byte> ModifierBitByVk = new Dictionary<int, byte>
    {
        [0xA2] = 0x01, // VK_LCONTROL -> Left Ctrl
        [0xA0] = 0x02, // VK_LSHIFT   -> Left Shift
        [0xA4] = 0x04, // VK_LMENU    -> Left Alt (Option)
        [0x5B] = 0x08, // VK_LWIN     -> Left GUI (Cmd)
        [0xA3] = 0x10, // VK_RCONTROL -> Right Ctrl
        [0xA1] = 0x20, // VK_RSHIFT   -> Right Shift
        [0xA5] = 0x40, // VK_RMENU    -> Right Alt (Option)
        [0x5C] = 0x80, // VK_RWIN     -> Right GUI (Cmd)
    };

    public static readonly IReadOnlyDictionary<int, byte> ConsumerBitByVk = new Dictionary<int, byte>
    {
        [0xAF] = 0x01, // VK_VOLUME_UP
        [0xAE] = 0x02, // VK_VOLUME_DOWN
        [0xAD] = 0x04, // VK_VOLUME_MUTE
        [0xB3] = 0x08, // VK_MEDIA_PLAY_PAUSE
        [0xB0] = 0x10, // VK_MEDIA_NEXT_TRACK
        [0xB1] = 0x20, // VK_MEDIA_PREV_TRACK
        [0xB2] = 0x40, // VK_MEDIA_STOP
    };

    public static readonly IReadOnlyDictionary<int, byte> KeyUsageByVk = BuildKeyUsageMap();

    private static Dictionary<int, byte> BuildKeyUsageMap()
    {
        var map = new Dictionary<int, byte>();
        for (int i = 0; i < 26; i++)
        {
            map[0x41 + i] = (byte)(0x04 + i); // A-Z
        }
        for (int i = 0; i < 9; i++)
        {
            map[0x31 + i] = (byte)(0x1E + i); // 1-9
        }
        map[0x30] = 0x27; // 0
        map[0x0D] = 0x28; // Enter
        map[0x1B] = 0x29; // Escape
        map[0x08] = 0x2A; // Backspace
        map[0x09] = 0x2B; // Tab
        map[0x20] = 0x2C; // Space
        map[0xBD] = 0x2D; // - _
        map[0xBB] = 0x2E; // = +
        map[0xDB] = 0x2F; // [ {
        map[0xDD] = 0x30; // ] }
        map[0xDC] = 0x31; // \ |
        map[0xBA] = 0x33; // ; :
        map[0xDE] = 0x34; // ' "
        map[0xC0] = 0x35; // ` ~
        map[0xBC] = 0x36; // , <
        map[0xBE] = 0x37; // . >
        map[0xBF] = 0x38; // / ?
        map[0x14] = 0x39; // Caps Lock

        for (int i = 0; i < 12; i++)
        {
            map[0x70 + i] = (byte)(0x3A + i); // F1-F12
        }

        map[0x2C] = 0x46; // PrintScreen
        map[0x91] = 0x47; // ScrollLock
        map[0x13] = 0x48; // Pause
        map[0x2D] = 0x49; // Insert
        map[0x24] = 0x4A; // Home
        map[0x21] = 0x4B; // PageUp
        map[0x2E] = 0x4C; // Delete
        map[0x23] = 0x4D; // End
        map[0x22] = 0x4E; // PageDown
        map[0x27] = 0x4F; // Right
        map[0x25] = 0x50; // Left
        map[0x28] = 0x51; // Down
        map[0x26] = 0x52; // Up

        // Numpad
        map[0x90] = 0x53; // NumLock
        map[0x6F] = 0x54; // Numpad /
        map[0x6A] = 0x55; // Numpad *
        map[0x6D] = 0x56; // Numpad -
        map[0x6B] = 0x57; // Numpad +
        for (int i = 0; i < 9; i++)
        {
            map[0x61 + i] = (byte)(0x59 + i); // Numpad 1-9
        }
        map[0x60] = 0x62; // Numpad 0
        map[0x6E] = 0x63; // Numpad .
        map[0xE2] = 0x64; // ISO <> / \|
        map[0x5D] = 0x65; // Application / Menu

        return map;
    }

    public static bool IsFunctionKeyVk(int vk) => vk is >= 0x70 and <= 0x7B;

    private static readonly IReadOnlyDictionary<char, (byte Mod, byte Usage)> AsciiPunctuation = new Dictionary<char, (byte, byte)>
    {
        ['0'] = (0x00, 0x27),
        ['\n'] = (0x00, 0x28),
        ['\t'] = (0x00, 0x2B),
        [' '] = (0x00, 0x2C),
        ['!'] = (0x02, 0x1E),
        ['@'] = (0x02, 0x1F),
        ['#'] = (0x02, 0x20),
        ['$'] = (0x02, 0x21),
        ['%'] = (0x02, 0x22),
        ['^'] = (0x02, 0x23),
        ['&'] = (0x02, 0x24),
        ['*'] = (0x02, 0x25),
        ['('] = (0x02, 0x26),
        [')'] = (0x02, 0x27),
        ['-'] = (0x00, 0x2D),
        ['_'] = (0x02, 0x2D),
        ['='] = (0x00, 0x2E),
        ['+'] = (0x02, 0x2E),
        ['['] = (0x00, 0x2F),
        ['{'] = (0x02, 0x2F),
        [']'] = (0x00, 0x30),
        ['}'] = (0x02, 0x30),
        ['\\'] = (0x00, 0x31),
        ['|'] = (0x02, 0x31),
        [';'] = (0x00, 0x33),
        [':'] = (0x02, 0x33),
        ['\''] = (0x00, 0x34),
        ['"'] = (0x02, 0x34),
        ['`'] = (0x00, 0x35),
        ['~'] = (0x02, 0x35),
        [','] = (0x00, 0x36),
        ['<'] = (0x02, 0x36),
        ['.'] = (0x00, 0x37),
        ['>'] = (0x02, 0x37),
        ['/'] = (0x00, 0x38),
        ['?'] = (0x02, 0x38),
    };

    public static bool TryEncodeAscii(char ch, out byte modifier, out byte usage)
    {
        modifier = 0;
        usage = 0;
        if (ch is >= 'a' and <= 'z')
        {
            usage = (byte)(0x04 + (ch - 'a'));
            return true;
        }
        if (ch is >= 'A' and <= 'Z')
        {
            modifier = 0x02;
            usage = (byte)(0x04 + (ch - 'A'));
            return true;
        }
        if (ch is >= '1' and <= '9')
        {
            usage = (byte)(0x1E + (ch - '1'));
            return true;
        }
        if (AsciiPunctuation.TryGetValue(ch, out var entry))
        {
            modifier = entry.Mod;
            usage = entry.Usage;
            return true;
        }
        return false;
    }
}
