using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace ShortcutSensei.Catalog;

internal static class ShortcutKeys
{
    public const string Next = "затем";

    private static readonly Dictionary<string, int> VirtualKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Backspace"] = 0x08, ["Tab"] = 0x09, ["Clear"] = 0x0C, ["Enter"] = 0x0D,
        ["Shift"] = 0x10, ["Ctrl"] = 0x11, ["Alt"] = 0x12, ["Pause"] = 0x13, ["Caps Lock"] = 0x14,
        ["Esc"] = 0x1B, ["Space"] = 0x20, ["Page Up"] = 0x21, ["Page Down"] = 0x22,
        ["End"] = 0x23, ["Home"] = 0x24, ["←"] = 0x25, ["↑"] = 0x26, ["→"] = 0x27, ["↓"] = 0x28,
        ["Print Screen"] = 0x2C, ["Insert"] = 0x2D, ["Delete"] = 0x2E, ["Menu"] = 0x5D,
        ["Num *"] = 0x6A, ["Num +"] = 0x6B, ["Num -"] = 0x6D, ["Num ."] = 0x6E, ["Num /"] = 0x6F,
        ["Num Lock"] = 0x90, ["Scroll Lock"] = 0x91,
        ["Browser Back"] = 0xA6, ["Browser Forward"] = 0xA7, ["Browser Search"] = 0xAA,
        ["Volume Mute"] = 0xAD, ["Volume Down"] = 0xAE, ["Volume Up"] = 0xAF,
        ["Media Next"] = 0xB0, ["Media Previous"] = 0xB1, ["Media Stop"] = 0xB2, ["Media Play/Pause"] = 0xB3,
        [";"] = 0xBA, [":"] = 0xBA, ["="] = 0xBB, ["+"] = 0xBB, [","] = 0xBC, ["<"] = 0xBC,
        ["-"] = 0xBD, ["_"] = 0xBD, ["."] = 0xBE, [">"] = 0xBE, ["/"] = 0xBF, ["?"] = 0xBF,
        ["`"] = 0xC0, ["~"] = 0xC0, ["["] = 0xDB, ["{"] = 0xDB, ["\\"] = 0xDC, ["|"] = 0xDC,
        ["]"] = 0xDD, ["}"] = 0xDD, ["'"] = 0xDE, ["\""] = 0xDE, ["OEM 102"] = 0xE2,
        ["!"] = '1', ["@"] = '2', ["#"] = '3', ["$"] = '4', ["%"] = '5',
        ["^"] = '6', ["&"] = '7', ["*"] = '8', ["("] = '9', [")"] = '0'
    };

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["control"] = "Ctrl", ["контрол"] = "Ctrl", ["windows"] = "Win", ["super"] = "Win",
        ["escape"] = "Esc", ["return"] = "Enter", ["spacebar"] = "Space", ["пробел"] = "Space",
        ["left"] = "←", ["arrowleft"] = "←", ["влево"] = "←", ["right"] = "→", ["arrowright"] = "→",
        ["вправо"] = "→", ["up"] = "↑", ["arrowup"] = "↑", ["вверх"] = "↑",
        ["down"] = "↓", ["arrowdown"] = "↓", ["вниз"] = "↓",
        ["pageup"] = "Page Up", ["pgup"] = "Page Up", ["pagedown"] = "Page Down", ["pgdn"] = "Page Down",
        ["del"] = "Delete", ["ins"] = "Insert"
    };

    public static string Canonicalize(string key) => Aliases.GetValueOrDefault(key, key);

    public static IEnumerable<int> GetVirtualKeys(string label)
    {
        string key = Canonicalize(label);
        if (key.Equals("Win", StringComparison.OrdinalIgnoreCase))
            return [0x5B, 0x5C];

        if (key.Equals("Стрелки", StringComparison.OrdinalIgnoreCase))
            return [0x25, 0x26, 0x27, 0x28];

        if (key.Length == 3 && key[1] == '–' && key[0] is >= '0' and <= '9'
            && key[2] is >= '0' and <= '9' && key[2] >= key[0])
            return Enumerable.Range(key[0], key[2] - key[0] + 1);

        if (VirtualKeys.TryGetValue(key, out int code))
            return [code];

        if (key.Length == 1)
        {
            char single = char.ToUpperInvariant(key[0]);
            if (single is >= 'A' and <= 'Z' or >= '0' and <= '9')
                return [single];
        }

        if (key.Length is 2 or 3 && key[0] == 'F'
            && int.TryParse(key.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int function)
            && function is >= 1 and <= 24)
            return [0x6F + function];

        if (key.Length == 5 && key.StartsWith("Num ", StringComparison.Ordinal) && key[4] is >= '0' and <= '9')
            return [0x60 + key[4] - '0'];

        return [];
    }
}
