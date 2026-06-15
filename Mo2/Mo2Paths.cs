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
            // The given root has no ini next to it. The likeliest reason is an "instance"
            // install (the MO2 GUI installer's default), where the ini and the mods/
            // profiles trees live under %LOCALAPPDATA%\ModOrganizer\<instance>\ while only
            // the exe is here. Name the instances we can find so the tester knows exactly
            // what to set MO2_ROOT to, instead of a bare "not found". (AUDIT H3.)
            var instances = FindLocalInstances();
            var hint = instances.Count > 0
                ? " This looks like an instance install (MO2's default): the ini and mods/profiles live " +
                  "under %LOCALAPPDATA%\\ModOrganizer\\<instance>, not next to ModOrganizer.exe. Set " +
                  "MO2_ROOT (or pass mo2Root) to one of these instance folders: " +
                  string.Join(", ", instances.Select(i => $"'{i.Path}'")) + "."
                : " For a portable install, point mo2Root at the folder that contains ModOrganizer.ini. " +
                  "For an instance install (MO2's default), set MO2_ROOT to %LOCALAPPDATA%\\ModOrganizer\\<instance>.";

            throw new ToolInputException("mo2_root_not_found",
                $"ModOrganizer.ini not found in '{root}'.{hint}");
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

    /// <summary>
    /// MO2 "instance" installs (the GUI installer's default) keep their ini and
    /// mods/profiles trees under %LOCALAPPDATA%\ModOrganizer\&lt;instance&gt;\ rather than
    /// next to ModOrganizer.exe. Returns every such folder that actually contains a
    /// ModOrganizer.ini, so callers can auto-detect or name them in an error. (AUDIT H3.)
    /// </summary>
    internal static IReadOnlyList<(string Name, string Path)> FindLocalInstances()
    {
        var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrWhiteSpace(localAppData)) return Array.Empty<(string, string)>();

        var instancesRoot = System.IO.Path.Combine(localAppData, "ModOrganizer");
        if (!Directory.Exists(instancesRoot)) return Array.Empty<(string, string)>();

        var result = new List<(string Name, string Path)>();
        foreach (var dir in Directory.EnumerateDirectories(instancesRoot))
        {
            if (File.Exists(System.IO.Path.Combine(dir, "ModOrganizer.ini")))
            {
                result.Add((System.IO.Path.GetFileName(dir)!, dir));
            }
        }

        return result;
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
