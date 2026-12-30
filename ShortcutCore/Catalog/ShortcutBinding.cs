using System.Collections.Generic;
using System.Linq;

namespace ShortcutSensei.Catalog;

public static class ShortcutBinding
{
    public const string Alternative = "или";

    public static IEnumerable<ShortcutStroke[][]> Parse(IReadOnlyList<string> labels, bool forPractice = false)
    {
        var sequence = new List<ShortcutStroke[]>();
        var step = new List<string>();
        foreach (string label in labels.Append(Alternative))
        {
            if (label is not (ShortcutKeys.Next or Alternative))
            {
                step.Add(label);
                continue;
            }

            sequence.Add(ParseStep(step, forPractice));
            step.Clear();
            if (label == Alternative)
            {
                if (sequence.All(strokes => strokes.Length > 0))
                    yield return sequence.ToArray();
                sequence.Clear();
            }
        }
    }

    private static ShortcutStroke[] ParseStep(List<string> labels, bool forPractice)
    {
        var modifiers = ShortcutModifiers.None;
        int[]? triggers = null;
        bool shiftedSymbol = false;
        foreach (string label in labels)
        {
            var keys = ShortcutKeys.GetVirtualKeys(label).ToArray();
            if (keys.Length == 0)
                return [];

            var modifier = ShortcutStroke.ModifierFor(keys[0]);
            if (modifier != ShortcutModifiers.None)
                modifiers |= modifier;
            else if (triggers is null)
            {
                triggers = keys;
                shiftedSymbol = label.Length == 1 && "~!@#$%^&*()_+{}|:\"<>?".Contains(label[0]);
            }
            else
                return [];
        }

        if (triggers is not null)
        {
            if (forPractice && shiftedSymbol)
            {
                var shifted = modifiers | ShortcutModifiers.Shift;
                if (modifiers == ShortcutModifiers.None)
                    return triggers.Select(key => new ShortcutStroke(shifted, key)).ToArray();
                if (shifted != modifiers)
                    return triggers.SelectMany(key => new[] { new ShortcutStroke(modifiers, key), new(shifted, key) }).ToArray();
            }
            return triggers.Select(key => new ShortcutStroke(modifiers, key)).ToArray();
        }
        if (!forPractice || labels.Count != 1)
            return [];

        return modifiers switch
        {
            ShortcutModifiers.Shift => [new(0, 0xA0), new(0, 0xA1)],
            ShortcutModifiers.Control => [new(0, 0xA2), new(0, 0xA3)],
            ShortcutModifiers.Alt => [new(0, 0xA4), new(0, 0xA5)],
            ShortcutModifiers.Windows => [new(0, 0x5B), new(0, 0x5C)],
            _ => []
        };
    }
}
