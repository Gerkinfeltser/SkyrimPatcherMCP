namespace SkyrimPatcherMcp.Mo2;

/// <summary>
/// Resolved locations for a Mod Organizer 2 instance (portable layout).
/// We read MO2's own files directly instead of going through its virtual
/// file system — the VFS is unreliable for long-running processes, and for
/// plugin-record work we only need to know where each plugin physically lives.
/// </summary>
public sealed record Mo2Paths
{
    public required string Root { get; init; }
    public required string ModsDir { get; init; }
    public required string ProfilesDir { get; init; }
    public required string OverwriteDir { get; init; }

    /// <summary>The game's Data folder (e.g. "&lt;Stock Game&gt;/Data") — source of base masters and CC content.</summary>
    public string? GameDataDir { get; init; }

    /// <summary>Profile currently selected in MO2, from ModOrganizer.ini.</summary>
    public string? SelectedProfile { get; init; }

    public static Mo2Paths Discover(string root)
    {
        // Universal chokepoint: every tool calls Discover, so guarding here keeps the
        // server from reading or writing the load order while the game is running.
        GameGuard.EnsureGameNotRunning();

        var iniPath = Path.Combine(root, "ModOrganizer.ini");
        if (!File.Exists(iniPath))
        {
            throw new FileNotFoundException(
                $"ModOrganizer.ini not found in '{root}'. Point mo2Root at the folder that contains " +
                "ModOrganizer.exe (a portable MO2 instance).");
        }

        var ini = ParseQtIni(iniPath);

        // Edition guard. Every read overlay and every patch write is pinned to
        // SkyrimSE (see LoadOrderCache / PatchTools). Parsing a Legendary Edition
        // (Form 43) load order as SE mis-reads or throws per plugin, which would
        // otherwise surface as a confusing pile of "failed to parse" errors that
        // read like the user's mods are broken. Detect LE from MO2's own gameName
        // and hard-fail with a clear, single message instead. (AUDIT H2 / M4.)
        var gameName = ini.GetValueOrDefault("General/gameName");
        if (IsLegendaryEdition(gameName))
        {
            throw new ToolInputException("unsupported_edition",
                $"Mod Organizer 2 reports this instance is '{gameName}' (Skyrim Legendary/Classic Edition). " +
                "This server supports Skyrim Special Edition only — LE plugins use an older record format " +
                "(Form 43) that it cannot read or patch correctly. Point it at a Special Edition (or AE/GOG) " +
                "MO2 instance.");
        }

        string ResolveDir(string settingsKey, string fallbackSubdir) =>
            ini.TryGetValue($"Settings/{settingsKey}", out var v) && !string.IsNullOrWhiteSpace(v)
                ? ExpandBaseDir(v, root, ini)
                : Path.Combine(root, fallbackSubdir);

        var gamePath = ini.GetValueOrDefault("General/gamePath");

        return new Mo2Paths
        {
            Root = root,
            ModsDir = ResolveDir("mod_directory", "mods"),
            ProfilesDir = ResolveDir("profiles_directory", "profiles"),
            OverwriteDir = ResolveDir("overwrite_directory", "overwrite"),
            GameDataDir = string.IsNullOrWhiteSpace(gamePath) ? null : Path.Combine(gamePath, "Data"),
            SelectedProfile = ini.GetValueOrDefault("General/selected_profile"),
        };
    }

    /// <summary>
    /// True only for Skyrim Legendary/Classic Edition, which MO2 names plainly "Skyrim"
    /// (the Special Edition, VR, AE and GOG builds all carry "Special Edition"/"VR" in the
    /// name and are left to pass through). Matching is exact so "Skyrim Special Edition"
    /// is never caught here.
    /// </summary>
    private static bool IsLegendaryEdition(string? gameName)
    {
        if (string.IsNullOrWhiteSpace(gameName)) return false;
        var name = gameName.Trim();
        return name.Equals("Skyrim", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Skyrim Legendary Edition", StringComparison.OrdinalIgnoreCase)
            || name.Equals("TESV", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>MO2 allows %BASE_DIR% in its directory settings.</summary>
    private static string ExpandBaseDir(string value, string root, Dictionary<string, string> ini)
    {
        var baseDir = ini.GetValueOrDefault("Settings/base_directory");
        if (string.IsNullOrWhiteSpace(baseDir)) baseDir = root;
        return value.Replace("%BASE_DIR%", baseDir, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Minimal parser for MO2's Qt-style ini file. Keys come back as "Section/key".
    /// Handles Qt's @ByteArray(...) wrapper and doubled backslashes
    /// (e.g. gamePath=@ByteArray(C:\\MO2\\Stock Game)).
    /// </summary>
    private static Dictionary<string, string> ParseQtIni(string path)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var section = "";

        foreach (var raw in File.ReadLines(path))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#')) continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1];
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0) continue;

            var key = line[..eq].Trim();
            var value = UnwrapQtValue(line[(eq + 1)..].Trim());
            result[$"{section}/{key}"] = value;
        }

        return result;
    }

    private static string UnwrapQtValue(string value)
    {
        const string byteArrayPrefix = "@ByteArray(";
        if (value.StartsWith(byteArrayPrefix, StringComparison.Ordinal) && value.EndsWith(')'))
        {
            value = value[byteArrayPrefix.Length..^1];
        }

        return value.Replace(@"\\", @"\");
    }
}
