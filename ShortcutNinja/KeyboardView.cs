using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShortcutSensei.Catalog;

namespace ShortcutNinja;

public sealed class KeyboardView : StackPanel
{
    private sealed record Cap(int Code, string Label, double Width = 1);

    private static readonly Brush Idle = Paint(45, 43, 52);
    private static readonly Brush Held = Paint(255, 199, 136);
    private static readonly Brush Hint = Paint(156, 227, 213);
    private static readonly Brush Wrong = Paint(255, 158, 170);
    private static readonly Brush Light = Paint(244, 241, 238);
    private static readonly Brush Dark = Paint(33, 25, 17);
    private readonly Dictionary<int, Button> _buttons = [];

    public event Action<int>? KeyTapped;

    public KeyboardView()
    {
        var functions = Enumerable.Range(1, 12).Select(n => new Cap(0x6F + n, $"F{n}"));
        AddRow(0x1B, "Esc", [.. functions, new(0x2C, "PrtSc"), new(0x91, "ScrLk"), new(0x13, "Pause"),
            new(0xA6, "◀ Web", 1.2), new(0xA7, "Web ▶", 1.2), new(0x0C, "Clr")]);
        AddRow(0xC0, "`", [.. Letters("1234567890"), new(0xBD, "−"), new(0xBB, "="), new(0x08, "Backspace", 2),
            new(0x2D, "Ins"), new(0x24, "Home"), new(0x21, "PgUp"), new(0x90, "Num"), new(0x6F, "/"), new(0x6A, "*"), new(0x6D, "−")]);
        AddRow(0x09, "Tab", [.. Letters("QWERTYUIOP"), new(0xDB, "["), new(0xDD, "]"), new(0xDC, "\\", 1.5),
            new(0x2E, "Del"), new(0x23, "End"), new(0x22, "PgDn"), new(0x67, "7"), new(0x68, "8"), new(0x69, "9"), new(0x6B, "+")], 1.5);
        AddRow(0x14, "Caps", [.. Letters("ASDFGHJKL"), new(0xBA, ";"), new(0xDE, "'"), new(0x0D, "Enter", 2.25),
            new(0, "", 3), new(0x64, "4"), new(0x65, "5"), new(0x66, "6")], 1.75);
        AddRow(0xA0, "Shift", [.. Letters("ZXCVBNM"), new(0xBC, ","), new(0xBE, "."), new(0xBF, "/"), new(0xA1, "Shift", 2.75),
            new(0, ""), new(0x26, "↑"), new(0, ""), new(0x61, "1"), new(0x62, "2"), new(0x63, "3")], 2.25);
        AddRow(0xA2, "Ctrl", [new(0x5B, "Win", 1.25), new(0xA4, "Alt", 1.25), new(0x20, "Пробел", 6.25),
            new(0xA5, "Alt", 1.25), new(0x5C, "Win", 1.25), new(0x5D, "Menu", 1.25), new(0xA3, "Ctrl", 1.25),
            new(0x25, "←"), new(0x28, "↓"), new(0x27, "→"), new(0x60, "0", 2), new(0x6E, ".")], 1.25);
    }

    public void ShowKeys(IReadOnlySet<int> physical, IReadOnlySet<int> virtualModifiers, int flashedKey,
        IReadOnlySet<int> hinted, IReadOnlySet<int> wrong)
    {
        foreach (var (code, button) in _buttons)
        {
            bool pressed = physical.Contains(code) || virtualModifiers.Contains(code) || code == flashedKey;
            Brush background = wrong.Contains(code) ? Wrong : pressed ? Held : hinted.Contains(code) ? Hint : Idle;
            button.Background = background;
            button.Foreground = background == Idle ? Light : Dark;
        }
    }

    internal static IEnumerable<int> KeysFor(ShortcutStroke stroke)
    {
        foreach (int key in new[] { 0xA2, 0xA1, 0xA4, 0x5B })
        {
            if ((stroke.Modifiers & ShortcutStroke.ModifierFor(key)) != 0)
                yield return key;
        }
        yield return stroke.Key;
    }

    internal string Describe(ShortcutStroke stroke) => string.Join(" + ", KeysFor(stroke).Select(code =>
        _buttons.TryGetValue(code, out var button) ? (string)button.Content : KeyInterop.KeyFromVirtualKey(code).ToString()));

    private void AddRow(int firstCode, string firstLabel, Cap[] rest, double firstWidth = 1)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        Children.Add(row);

        foreach (var cap in rest.Prepend(new Cap(firstCode, firstLabel, firstWidth)))
        {
            double width = cap.Width * 44;
            if (cap.Code == 0)
            {
                row.Children.Add(new Border { Width = width });
                continue;
            }

            var button = new Button
            {
                Content = cap.Label, Width = width - 4, Height = 35, Margin = new Thickness(2),
                Padding = new Thickness(0), Focusable = false, FontSize = 12, Background = Idle, Foreground = Light
            };
            AutomationProperties.SetName(button, cap.Label);
            button.Click += (_, _) => KeyTapped?.Invoke(cap.Code);
            _buttons.Add(cap.Code, button);
            row.Children.Add(button);
        }
    }

    private static IEnumerable<Cap> Letters(string letters) => letters.Select(letter => new Cap(letter, letter.ToString()));

    private static Brush Paint(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }
}
