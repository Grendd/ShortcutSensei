using System;
using System.Collections.Generic;
using System.Linq;
using ShortcutSensei.Catalog;

namespace ShortcutNinja;

internal sealed record Question(string Title, IReadOnlyList<ShortcutStroke[][]> Answers);

internal static class TrainingDeck
{
    public const int RoundSize = 10;

    public static Question[] Create(IEnumerable<ShortcutProfile> profiles, bool popularOnly)
    {
        var answers = new Dictionary<string, List<ShortcutStroke[][]>>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            var popular = new HashSet<string>(profile.Popular ?? [], StringComparer.Ordinal);
            foreach (var group in profile.Groups)
            foreach (var shortcut in group.Shortcuts)
            {
                if (popularOnly && !popular.Contains(ShortcutCatalog.CommandId(group, shortcut)))
                    continue;

                var bindings = ShortcutBinding.Parse(shortcut.Keys, forPractice: true).ToArray();
                if (bindings.Length == 0)
                    continue;

                if (!answers.TryGetValue(shortcut.Action, out var variants))
                    answers.Add(shortcut.Action, variants = []);
                variants.AddRange(bindings);
            }
        }

        return answers.Select(entry => new Question(entry.Key, entry.Value)).ToArray();
    }

    public static Question[] Deal(Question[] deck)
    {
        var shuffled = (Question[])deck.Clone();
        Random.Shared.Shuffle(shuffled);
        return shuffled.Take(RoundSize).ToArray();
    }
}

internal enum AttemptResult { Wrong, Continue, Correct }

internal sealed class ShortcutAttempt(Question question)
{
    private IReadOnlyList<ShortcutStroke[][]> _remaining = question.Answers;
    private int _step;

    public ShortcutStroke NextHint => _remaining[0][_step][0];

    public bool Expects(ShortcutStroke stroke) => _remaining.Any(binding => binding[_step].Contains(stroke));

    public AttemptResult Press(ShortcutStroke stroke)
    {
        var matched = _remaining.Where(binding => binding[_step].Contains(stroke)).ToArray();
        if (matched.Length == 0)
        {
            Reset();
            return AttemptResult.Wrong;
        }

        _step++;
        if (matched.Any(binding => binding.Length == _step))
        {
            Reset();
            return AttemptResult.Correct;
        }

        _remaining = matched;
        return AttemptResult.Continue;
    }

    public void Reset()
    {
        _remaining = question.Answers;
        _step = 0;
    }
}
