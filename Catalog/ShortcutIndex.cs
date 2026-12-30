using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShortcutSensei.Catalog;

internal enum ShortcutContext { None, VsCodeTerminal, ChromeDevTools }

public sealed record ShortcutRow(string? Heading, string Section, Shortcut Shortcut, long PersonalCount, string Id,
    bool IsHidden, bool CanMarkForStudy, int? StudyTarget)
{
    public bool IsMarkedForStudy => StudyTarget.HasValue;
    public string CountLabel => StudyTarget is int target ? $"{PersonalCount} / {target}" : $"{PersonalCount}";
    public string CompactKeys => string.Join('+', Shortcut.Keys)
        .Replace($"+{ShortcutKeys.Next}+", " → ", StringComparison.Ordinal)
        .Replace("+или+", " / ", StringComparison.Ordinal);
}

internal sealed class ShortcutIndex
{
    private sealed record Entry(string Group, Shortcut Shortcut, string CommandId, string Id, int Popularity,
        ShortcutContext Context, string SearchText, List<HashSet<int>> Steps);
    private sealed record SearchTerm(string Text, string Key, int[][]? Chord);
    private static readonly Regex TerminalFocus = new(@"(?<![!\w])\bterminal(?:Focus(?:InAny)?|EditorFocus|Find(?:Input)?Focused|TabsFocus|ChatFocus)\b");
    private static readonly Regex NoTerminalFocus = new(@"!\s*terminal(?:Focus(?:InAny)?|EditorFocus)\b");
    private readonly List<Entry> _entries = [];
    private readonly HashSet<int> _trackedKeys = [];

    public ShortcutIndex(ShortcutProfile profile)
    {
        var popularity = new Dictionary<string, int>(StringComparer.Ordinal);
        if (profile.Popular is { } popular)
        {
            for (int i = 0; i < popular.Count; i++)
                popularity.TryAdd(popular[i], popular.Count - i);
        }

        foreach (var group in profile.Groups)
        foreach (var shortcut in group.Shortcuts)
        {
            List<HashSet<int>> steps = [[]];
            foreach (string key in shortcut.Keys)
            {
                if (key is ShortcutKeys.Next or ShortcutBinding.Alternative)
                    steps.Add([]);
                else
                    steps[^1].UnionWith(ShortcutKeys.GetVirtualKeys(key));
            }

            foreach (var step in steps)
                _trackedKeys.UnionWith(step);

            string searchText = string.Join(' ', shortcut.Action, shortcut.Command, group.Name,
                string.Join(' ', shortcut.Keys.Select(ShortcutKeys.Canonicalize)));
            string id = ShortcutCatalog.CommandId(group, shortcut);
            string rowId = JsonSerializer.Serialize(new { group.Name, Command = id, shortcut.Keys, shortcut.Context });
            _entries.Add(new Entry(group.Name, shortcut, id, rowId, popularity.GetValueOrDefault(id),
                ClassifyContext(group, shortcut), searchText, steps));
        }
    }

    public int Count => _entries.Count;
    public IReadOnlySet<int> TrackedKeys => _trackedKeys;

    public int CountHidden(IReadOnlySet<string> hidden) => _entries.Count(entry => hidden.Contains(entry.Id));

    public List<ShortcutRow> Find(string query, IReadOnlySet<int> held, IReadOnlyDictionary<string, long> personalCounts,
        IReadOnlySet<string> hidden, IReadOnlySet<string> study, bool showHidden, bool showLearned,
        int learningTarget, ShortcutContext context, out int total)
    {
        string normalized = Regex.Replace(query.Trim(), @"[ \t]*\+[ \t]*", "+");
        normalized = Regex.Replace(normalized, @"\bPage[ -]+(Up|Down)\b", "Page$1", RegexOptions.IgnoreCase);
        var words = normalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var terms = words.Select(ParseTerm).ToArray();
        if (words.Length > 1)
        {
            var keys = words.Select(word => ShortcutKeys.GetVirtualKeys(word).ToArray()).ToArray();
            if (keys.All(part => part.Length > 0) && keys.Any(part => part.Any(key => key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C)))
                terms = [new SearchTerm(normalized, normalized, keys)];
        }

        var visible = _entries.Where(entry => hidden.Contains(entry.Id) == showHidden &&
            (showHidden || (personalCounts.GetValueOrDefault(entry.CommandId) >= learningTarget) == showLearned)).ToList();
        total = visible.Count;
        bool canMarkForStudy = !showHidden && !showLearned;
        var results = visible.Where(entry => terms.All(term => Matches(entry, term)))
            .Select(entry => (Entry: entry, Held: Score(entry.Steps, held),
                Personal: Math.Max(0, personalCounts.GetValueOrDefault(entry.CommandId)),
                Marked: canMarkForStudy && study.Contains(entry.Id),
                Contextual: canMarkForStudy && context != ShortcutContext.None && entry.Context == context))
            .OrderByDescending(result => result.Marked)
            .ThenByDescending(result => result.Held)
            .ThenByDescending(result => result.Contextual)
            .ThenByDescending(result => result.Personal)
            .ThenByDescending(result => result.Entry.Popularity);

        List<ShortcutRow> rows = [];
        string? previousHeading = null;
        foreach (var (entry, heldCount, personalCount, marked, contextual) in results)
        {
            string heading = marked ? "На изучение"
                : heldCount > 0 ? "По удерживаемым клавишам"
                : contextual ? context == ShortcutContext.VsCodeTerminal ? "В терминале VS Code" : "В Chrome DevTools"
                : personalCount > 0 ? "Мои частые команды"
                : entry.Popularity > 0 ? "Популярные по подборкам"
                : entry.Group;
            rows.Add(new ShortcutRow(heading == previousHeading ? null : heading, heading, entry.Shortcut, personalCount,
                entry.Id, showHidden, canMarkForStudy, marked ? learningTarget : null));
            previousHeading = heading;
        }

        return rows;
    }

    private static ShortcutContext ClassifyContext(ShortcutGroup group, Shortcut shortcut)
    {
        if (group.Name.StartsWith("DevTools ·", StringComparison.Ordinal))
            return ShortcutContext.ChromeDevTools;

        string condition = shortcut.Context ?? "";
        bool hasTerminalCommand = shortcut.Command?.StartsWith("workbench.action.terminal.", StringComparison.Ordinal) == true;
        if (TerminalFocus.IsMatch(condition) || (hasTerminalCommand && !NoTerminalFocus.IsMatch(condition)))
            return ShortcutContext.VsCodeTerminal;

        return ShortcutContext.None;
    }

    private static SearchTerm ParseTerm(string text)
    {
        // A doubled plus can denote the key itself, as in Ctrl++.
        const char literalPlus = '\u0001';
        var parts = text.Replace("++", $"+{literalPlus}", StringComparison.Ordinal)
            .Split('+', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1)
        {
            var chord = parts.Select(part => ShortcutKeys.GetVirtualKeys(part.Replace(literalPlus, '+')).ToArray())
                .ToArray();
            if (chord.All(keys => keys.Length > 0))
                return new SearchTerm(text, text, chord);
        }

        return new SearchTerm(text, ShortcutKeys.Canonicalize(parts.Length == 1 ? parts[0] : text), null);
    }

    private static bool Matches(Entry entry, SearchTerm term)
    {
        if (term.Chord is { } chord)
            return entry.Steps.Any(step => chord.All(part => part.Any(step.Contains)));

        return entry.SearchText.Contains(term.Text, StringComparison.OrdinalIgnoreCase)
            || entry.SearchText.Contains(term.Key, StringComparison.OrdinalIgnoreCase);
    }

    private static int Score(List<HashSet<int>> steps, IReadOnlySet<int> held)
    {
        if (held.Count == 0)
            return 0;

        int best = 0;
        foreach (var step in steps)
        {
            int matches = held.Count(step.Contains);
            best = Math.Max(best, matches);
        }

        return best;
    }
}
