using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using ShortcutSensei.Windows;

namespace ShortcutSensei;

internal sealed record PanelLocation(int X, int Y, string Monitor, double? Width = null, double? Height = null);

internal sealed class UserState : IDisposable
{
    private sealed record Settings(PanelLocation? Panel, Dictionary<string, Dictionary<string, long>>? Counts,
        Dictionary<string, HashSet<string>>? Hidden = null, bool SidebarCollapsed = false,
        HotkeyBinding? Hotkey = null, int LearningTarget = DefaultLearningTarget,
        Dictionary<string, HashSet<string>>? Study = null);

    public const int DefaultLearningTarget = 50;

    private static readonly IReadOnlyDictionary<string, long> EmptyCounts = new Dictionary<string, long>();
    private readonly Dictionary<string, Dictionary<string, long>> _counts;
    private readonly Dictionary<string, HashSet<string>> _hidden;
    private readonly Dictionary<string, HashSet<string>> _study;
    private static readonly IReadOnlySet<string> EmptyShortcuts = new HashSet<string>();
    private readonly DispatcherTimer _saveTimer;
    private readonly string _file;
    private bool _dirty;

    internal UserState(Dispatcher dispatcher, string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShortcutSensei");
        _file = Path.Combine(directory, "settings.json");
        var settings = Load(_file);
        Panel = settings?.Panel;
        SidebarCollapsed = settings?.SidebarCollapsed == true;
        Hotkey = settings?.Hotkey is { IsValid: true } hotkey ? hotkey : HotkeyBinding.Default;
        LearningTarget = settings is { LearningTarget: > 0 } ? settings.LearningTarget : DefaultLearningTarget;
        _counts = settings?.Counts ?? [];
        _hidden = settings?.Hidden ?? [];
        _study = settings?.Study ?? [];
        _saveTimer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _saveTimer.Tick += (_, _) => Save();
    }

    public PanelLocation? Panel { get; private set; }
    public bool SidebarCollapsed { get; private set; }
    public HotkeyBinding Hotkey { get; private set; }
    public int LearningTarget { get; private set; }
    public event Action<string>? CountsChanged;

    public IReadOnlyDictionary<string, long> CountsFor(string profile) =>
        _counts.GetValueOrDefault(profile) ?? EmptyCounts;

    public IReadOnlySet<string> HiddenFor(string profile) =>
        _hidden.GetValueOrDefault(profile) ?? EmptyShortcuts;

    public IReadOnlySet<string> StudyFor(string profile) =>
        _study.GetValueOrDefault(profile) ?? EmptyShortcuts;

    public void SetHidden(string profile, string shortcut, bool hidden) =>
        SetShortcutFlag(_hidden, profile, shortcut, hidden);

    public void SetStudy(string profile, string shortcut, bool marked) =>
        SetShortcutFlag(_study, profile, shortcut, marked);

    private void SetShortcutFlag(Dictionary<string, HashSet<string>> profiles, string profile, string shortcut, bool enabled)
    {
        if (enabled)
        {
            if (!profiles.TryGetValue(profile, out var entries) || entries is null)
                profiles[profile] = entries = [];
            if (entries.Add(shortcut))
                MarkDirty();
        }
        else if (profiles.TryGetValue(profile, out var entries) && entries?.Remove(shortcut) == true)
        {
            if (entries.Count == 0)
                profiles.Remove(profile);
            MarkDirty();
        }
    }

    public void Record(string profile, string command)
    {
        if (!_counts.TryGetValue(profile, out var counts) || counts is null)
            _counts[profile] = counts = [];

        long count = Math.Max(0, counts.GetValueOrDefault(command));
        if (count == long.MaxValue)
            return;

        counts[command] = count + 1;
        MarkDirty();
        CountsChanged?.Invoke(profile);
    }

    public void MovePanel(PanelLocation location)
    {
        if (Panel == location)
            return;

        Panel = location;
        MarkDirty();
    }

    public void SetSidebarCollapsed(bool collapsed)
    {
        if (SidebarCollapsed == collapsed)
            return;

        SidebarCollapsed = collapsed;
        MarkDirty();
    }

    public void SetLearningSettings(HotkeyBinding hotkey, int target)
    {
        Hotkey = hotkey;
        LearningTarget = target;
        MarkDirty();
    }

    public void Reset()
    {
        _counts.Clear();
        _hidden.Clear();
        _study.Clear();
        Panel = null;
        SidebarCollapsed = false;
        SetLearningSettings(HotkeyBinding.Default, DefaultLearningTarget);
        Save();
    }

    private void MarkDirty()
    {
        _dirty = true;
        _saveTimer.Start();
    }

    private static Settings? Load(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<Settings>(stream);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void Save()
    {
        _saveTimer.Stop();
        if (!_dirty)
            return;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            string temporary = _file + ".tmp";
            using (var stream = File.Create(temporary))
                JsonSerializer.Serialize(stream, new Settings(Panel, _counts, _hidden, SidebarCollapsed, Hotkey, LearningTarget, _study));
            File.Move(temporary, _file, overwrite: true);
            _dirty = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Shortcut Sensei could not save its local settings: {0}", error.GetType().Name);
        }
    }

    public void Dispose() => Save();
}
