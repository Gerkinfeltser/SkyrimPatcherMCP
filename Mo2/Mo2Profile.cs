namespace SkyrimPatcherMcp.Mo2;

/// <summary>One plugin in the resolved load order.</summary>
public sealed record PluginEntry
{
    /// <summary>Position in the load order (0 = Skyrim.esm in a normal setup).</summary>
    public required int Index { get; init; }

    public required string FileName { get; init; }

    public required bool Enabled { get; init; }

    /// <summary>
    /// False for plugins the game force-loads (base masters, Creation Club content):
    /// MO2 lists those only in loadorder.txt, never in plugins.txt.
    /// </summary>
    public required bool ManagedByMo2 { get; init; }

    /// <summary>Where the winning copy of the file lives: a mod folder name, "overwrite", or "game data".</summary>
    public string? Source { get; init; }

    /// <summary>Absolute path to the physical plugin file, or null if it could not be located.</summary>
    public string? FilePath { get; init; }

    public bool FileExists => FilePath is not null;
}

/// <summary>
/// Parses an MO2 profile into an ordered, physically-resolved plugin list.
///
/// File semantics (verified against a live 3,500+ plugin Wabbajack portable instance):
///  - loadorder.txt  : every plugin in load order, including force-loaded base masters. One name per line.
///  - plugins.txt    : managed plugins only. '*' prefix = enabled, no prefix = installed but disabled.
///                     Base game + CC plugins are absent and implicitly always active.
///  - modlist.txt    : mod folders, HIGHEST priority first. '+' = enabled, '-' = disabled,
///                     '*' = unmanaged (DLC), names ending in "_separator" are UI separators.
///  - '#' lines are comments in all three files.
///
/// Physical resolution priority (who supplies the actual file when several mods ship the
/// same plugin name): overwrite/ beats everything, then enabled mods by modlist priority,
/// then the game Data folder.
/// </summary>
public sealed class Mo2Profile
{
    public required string Name { get; init; }
    public required IReadOnlyList<PluginEntry> Plugins { get; init; }

    private static readonly string[] PluginExtensions = [".esp", ".esm", ".esl"];

    public static Mo2Profile Load(Mo2Paths paths, string? profileName = null)
    {
        var name = profileName ?? paths.SelectedProfile
            ?? throw new InvalidOperationException(
                "No profile specified and ModOrganizer.ini has no selected_profile.");

        var profileDir = Path.Combine(paths.ProfilesDir, name);
        if (!Directory.Exists(profileDir))
        {
            var available = Directory.Exists(paths.ProfilesDir)
                ? string.Join(", ", Directory.EnumerateDirectories(paths.ProfilesDir).Select(Path.GetFileName))
                : "(none)";
            throw new DirectoryNotFoundException(
                $"Profile '{name}' not found in '{paths.ProfilesDir}'. Available profiles: {available}");
        }

        var loadOrder = ReadListFile(Path.Combine(profileDir, "loadorder.txt")).ToList();

        // plugins.txt: presence = managed by MO2, '*' = enabled.
        var pluginsTxtOrder = new List<string>();
        var enabledState = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReadListFile(Path.Combine(profileDir, "plugins.txt")))
        {
            var (pluginName, enabled) = line.StartsWith('*') ? (line[1..], true) : (line, false);
            pluginsTxtOrder.Add(pluginName);
            enabledState[pluginName] = enabled;
        }

        var fileIndex = BuildPluginFileIndex(paths, Path.Combine(profileDir, "modlist.txt"));

        var entries = new List<PluginEntry>(loadOrder.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var plugin in loadOrder)
        {
            if (!seen.Add(plugin)) continue;
            entries.Add(MakeEntry(entries.Count, plugin, enabledState, fileIndex));
        }

        // Defensive: anything in plugins.txt that loadorder.txt missed goes at the end.
        foreach (var plugin in pluginsTxtOrder)
        {
            if (!seen.Add(plugin)) continue;
            entries.Add(MakeEntry(entries.Count, plugin, enabledState, fileIndex));
        }

        return new Mo2Profile { Name = name, Plugins = entries };
    }

    private static PluginEntry MakeEntry(
        int index,
        string plugin,
        Dictionary<string, bool> enabledState,
        Dictionary<string, (string Path, string Source)> fileIndex)
    {
        var managed = enabledState.TryGetValue(plugin, out var enabled);
        var located = fileIndex.TryGetValue(plugin, out var file);

        return new PluginEntry
        {
            Index = index,
            FileName = plugin,
            Enabled = !managed || enabled, // absent from plugins.txt => force-loaded => active
            ManagedByMo2 = managed,
            Source = located ? file.Source : null,
            FilePath = located ? file.Path : null,
        };
    }

    /// <summary>
    /// Maps plugin file name -> (physical path, source), honoring MO2 priority.
    /// Sources are indexed highest-priority first and TryAdd never overwrites,
    /// so the first writer wins exactly like MO2's conflict resolution.
    /// </summary>
    private static Dictionary<string, (string Path, string Source)> BuildPluginFileIndex(
        Mo2Paths paths, string modlistPath)
    {
        var index = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);

        void IndexDir(string? dir, string source)
        {
            if (dir is null || !Directory.Exists(dir)) return;

            // MO2 only recognizes plugins at the top level of a mod folder.
            foreach (var file in Directory.EnumerateFiles(dir, "*.es?", SearchOption.TopDirectoryOnly))
            {
                if (PluginExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                {
                    index.TryAdd(Path.GetFileName(file), (file, source));
                }
            }
        }

        IndexDir(paths.OverwriteDir, "overwrite");

        foreach (var mod in ReadEnabledMods(modlistPath))
        {
            IndexDir(Path.Combine(paths.ModsDir, mod), mod);
        }

        IndexDir(paths.GameDataDir, "game data");

        return index;
    }

    /// <summary>Enabled mod folder names for a profile, highest priority first.</summary>
    public static IReadOnlyList<string> GetEnabledModFolders(Mo2Paths paths, string? profileName = null)
    {
        var name = profileName ?? paths.SelectedProfile
            ?? throw new InvalidOperationException(
                "No profile specified and ModOrganizer.ini has no selected_profile.");

        return ReadEnabledMods(Path.Combine(paths.ProfilesDir, name, "modlist.txt")).ToList();
    }

    private static IEnumerable<string> ReadEnabledMods(string modlistPath)
    {
        foreach (var line in ReadListFile(modlistPath))
        {
            if (!line.StartsWith('+')) continue; // '-' disabled, '*' unmanaged DLC (covered by game data)

            var modName = line[1..];
            if (modName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase)) continue;

            yield return modName;
        }
    }

    private static IEnumerable<string> ReadListFile(string path)
    {
        if (!File.Exists(path)) yield break;

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            yield return line;
        }
    }
}
