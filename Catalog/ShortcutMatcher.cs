using System;
using System.Collections.Generic;
using System.Linq;

namespace ShortcutSensei.Catalog;

[Flags]
internal enum ShortcutModifiers
{
    None = 0, Shift = 1, Control = 2, Alt = 4, Windows = 8
}

internal readonly record struct ShortcutStroke(ShortcutModifiers Modifiers, int Key)
{
    public static ShortcutModifiers ModifierFor(int key) => key switch
    {
        0x10 or 0xA0 or 0xA1 => ShortcutModifiers.Shift,
        0x11 or 0xA2 or 0xA3 => ShortcutModifiers.Control,
        0x12 or 0xA4 or 0xA5 => ShortcutModifiers.Alt,
        0x5B or 0x5C => ShortcutModifiers.Windows,
        _ => ShortcutModifiers.None
    };

    public bool CanStartSequence => (Modifiers & ~ShortcutModifiers.Shift) != 0
        || Key is >= 0x70 and <= 0x87 or 0xA6 or 0xA7;
}

internal sealed class ShortcutMatcher
{
    private sealed class Node
    {
        public Dictionary<ShortcutStroke, Node> Next { get; } = [];
        public HashSet<string> Commands { get; } = new(StringComparer.Ordinal);
        public int Priority { get; private set; } = -1;

        public void AddCommand(string command, int priority)
        {
            if (priority < Priority)
                return;
            if (priority > Priority)
            {
                Commands.Clear();
                Priority = priority;
            }
            Commands.Add(command);
        }
    }

    private const int SequenceTimeoutMs = 1800;
    private readonly Node _root = new();
    private Node? _pending;
    private long _lastStroke;

    public ShortcutMatcher(ShortcutProfile profile)
    {
        foreach (var group in profile.Groups)
        foreach (var shortcut in group.Shortcuts)
        {
            string id = ShortcutCatalog.CommandId(group, shortcut);
            // Prefer a standard entry to a duplicate that requires a special editor or DevTools context.
            int priority = group.Name.StartsWith("DevTools ·", StringComparison.Ordinal) ||
                (shortcut.Command is not null && shortcut.Context is not null and not "true") ? 0 : 1;

            var sequence = new List<ShortcutStroke[]>();
            var step = new List<string>();
            foreach (string key in shortcut.Keys)
            {
                if (key is ShortcutKeys.Next or "или")
                {
                    sequence.Add(ParseStep(step));
                    step.Clear();
                    if (key == "или")
                    {
                        AddSequence(sequence, id, priority);
                        sequence.Clear();
                    }
                }
                else
                    step.Add(key);
            }
            sequence.Add(ParseStep(step));
            AddSequence(sequence, id, priority);
        }
    }

    public string? Press(ShortcutStroke stroke, long now)
    {
        Node? node = null;
        if (_pending is not null && now - _lastStroke <= SequenceTimeoutMs)
            _pending.Next.TryGetValue(stroke, out node);

        if (node is null)
            _root.Next.TryGetValue(stroke, out node);

        _lastStroke = now;
        _pending = node is not null && node.Next.Count > 0 ? node : null;
        return _pending is null && node?.Commands.Count == 1 ? node.Commands.First() : null;
    }

    public void Reset() => _pending = null;

    private void AddSequence(List<ShortcutStroke[]> sequence, string id, int priority)
    {
        if (sequence.Any(step => step.Length == 0) || !sequence[0][0].CanStartSequence)
            return;

        AddStep(_root, sequence, 0, id, priority);
    }

    private static void AddStep(Node parent, List<ShortcutStroke[]> sequence, int index, string id, int priority)
    {
        if (index == sequence.Count)
        {
            parent.AddCommand(id, priority);
            return;
        }

        foreach (var stroke in sequence[index])
        {
            if (!parent.Next.TryGetValue(stroke, out var next))
                parent.Next.Add(stroke, next = new Node());
            AddStep(next, sequence, index + 1, id, priority);
        }
    }

    private static ShortcutStroke[] ParseStep(List<string> labels)
    {
        var modifiers = ShortcutModifiers.None;
        int[]? triggers = null;
        foreach (string label in labels)
        {
            var keys = ShortcutKeys.GetVirtualKeys(label).ToArray();
            if (keys.Length == 0)
                return [];

            var modifier = ShortcutStroke.ModifierFor(keys[0]);
            if (modifier != ShortcutModifiers.None)
                modifiers |= modifier;
            else if (triggers is null)
                triggers = keys;
            else
                return [];
        }

        return triggers?.Select(key => new ShortcutStroke(modifiers, key)).ToArray() ?? [];
    }
}
