using System;
using System.Collections.Generic;
using System.Text.Json;

namespace ShortcutSensei.Catalog;

public sealed record Shortcut(string Action, IReadOnlyList<string> Keys, string? Command = null, string? Context = null);

public sealed record ShortcutGroup(string Name, IReadOnlyList<Shortcut> Shortcuts);

public sealed record ShortcutProfile(
    string Name, IReadOnlyList<string> Executables, IReadOnlyList<ShortcutGroup> Groups,
    IReadOnlyList<string>? Popular = null, bool IsWindows = false)
{
    public string UsageId => IsWindows ? "windows" : Executables[0].ToLowerInvariant();
}

public sealed class ShortcutCatalog
{
    private readonly Dictionary<string, ShortcutProfile> _profiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ShortcutProfile> _allProfiles = [];
    public IReadOnlyList<ShortcutProfile> Profiles => _allProfiles;
    public ShortcutProfile? WindowsProfile { get; private set; }

    public static ShortcutCatalog Load()
    {
        var catalog = new ShortcutCatalog();
        var assembly = typeof(ShortcutCatalog).Assembly;
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        foreach (string resource in assembly.GetManifestResourceNames())
        {
            if (!resource.StartsWith("ShortcutSensei.Profiles.", StringComparison.Ordinal) ||
                !resource.EndsWith(".json", StringComparison.Ordinal))
                continue;

            using var stream = assembly.GetManifestResourceStream(resource)!;
            var profile = JsonSerializer.Deserialize<ShortcutProfile>(stream, options)
                ?? throw new JsonException($"Shortcut profile is empty: {resource}");
            catalog._allProfiles.Add(profile);

            if (profile.IsWindows)
                catalog.WindowsProfile = profile;

            foreach (string executable in profile.Executables)
                catalog._profiles.Add(executable, profile);
        }

        return catalog;
    }

    public ShortcutProfile? Find(string? executable, bool isWindowsShell = false) =>
        isWindowsShell ? WindowsProfile : executable is not null ? _profiles.GetValueOrDefault(executable) : null;

    public static string CommandId(ShortcutGroup group, Shortcut shortcut) =>
        shortcut.Command ?? $"{group.Name}/{shortcut.Action}";
}
