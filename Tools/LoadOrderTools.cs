using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

[McpServerToolType]
public static class LoadOrderTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — saves agent tokens

    [McpServerTool(Name = "list_load_order")]
    [Description(
        "Lists the active plugin load order for a Mod Organizer 2 profile, with each plugin resolved " +
        "to the physical file it comes from (mod folder, overwrite, or game data). Reads MO2's profile " +
        "files directly — no VFS, works against any portable MO2 setup. Results are paged; use offset/limit.")]
    public static string ListLoadOrder(
        [Description("MO2 root folder (the one containing ModOrganizer.exe). Defaults to the MO2_ROOT environment variable.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Also include plugins that are installed but disabled.")]
        bool includeDisabled = false,
        [Description("Only return plugins whose file name contains this text (case-insensitive).")]
        string? filter = null,
        [Description("Skip this many entries (paging).")]
        int offset = 0,
        [Description("Maximum entries to return. 0 = no limit. Large modlists can exceed 3500 plugins, so page through.")]
        int limit = 200) => ToolGuard.Run("list_load_order", () =>
    {
        var paths = Mo2Paths.Discover(ResolveRoot(mo2Root));
        var prof = Mo2Profile.Load(paths, profile);

        IEnumerable<PluginEntry> query = prof.Plugins;
        if (!includeDisabled) query = query.Where(p => p.Enabled);
        if (!string.IsNullOrEmpty(filter))
        {
            query = query.Where(p => p.FileName.Contains(filter, StringComparison.OrdinalIgnoreCase));
        }

        var matched = query.ToList();
        var page = limit > 0 ? matched.Skip(offset).Take(limit).ToList() : matched.Skip(offset).ToList();

        return JsonSerializer.Serialize(new
        {
            profile = prof.Name,
            mo2Root = paths.Root,
            totalInLoadOrder = prof.Plugins.Count,
            matched = matched.Count,
            returned = page.Count,
            offset,
            missingFiles = matched.Count(p => !p.FileExists),
            plugins = page.Select(p => new
            {
                p.Index,
                p.FileName,
                p.Enabled,
                p.ManagedByMo2,
                p.Source,
                p.FilePath,
                p.FileExists,
            }),
        }, Json);
    });

    [McpServerTool(Name = "list_profiles")]
    [Description("Lists the MO2 profiles available in this installation and which one is currently selected.")]
    public static string ListProfiles(
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable.")]
        string? mo2Root = null) => ToolGuard.Run("list_profiles", () =>
    {
        var paths = Mo2Paths.Discover(ResolveRoot(mo2Root));

        var profiles = Directory.Exists(paths.ProfilesDir)
            ? Directory.EnumerateDirectories(paths.ProfilesDir).Select(d => Path.GetFileName(d)!).ToArray()
            : Array.Empty<string>();

        return JsonSerializer.Serialize(new
        {
            mo2Root = paths.Root,
            selectedProfile = paths.SelectedProfile,
            profiles,
        }, Json);
    });

    [McpServerTool(Name = "get_plugin_header")]
    [Description(
        "Opens one plugin file with Mutagen (read-only binary overlay) and returns its header: author, " +
        "description, masters, record count, and flags (ESM/ESL). Use this to verify a plugin parses and " +
        "to see what it depends on. Never writes anything.")]
    public static string GetPluginHeader(
        [Description("Plugin file name exactly as it appears in the load order, e.g. 'Lux Via.esp'.")]
        string plugin,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null) => ToolGuard.Run("get_plugin_header", () =>
    {
        var paths = Mo2Paths.Discover(ResolveRoot(mo2Root));
        var prof = Mo2Profile.Load(paths, profile);

        var entry = prof.Plugins.FirstOrDefault(
                p => p.FileName.Equals(plugin, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolInputException("plugin_not_found",
                $"Plugin '{plugin}' is not in the load order of profile '{prof.Name}'.");

        if (entry.FilePath is null)
        {
            throw new FileNotFoundException(
                $"Plugin '{plugin}' is in the load order but no physical file was found for it " +
                "(checked overwrite, enabled mod folders, and game data).");
        }

        // Read-only overlay: lazy, memory-mapped, never mutates the file.
        using var mod = SkyrimMod.CreateFromBinaryOverlay(
            new ModPath(entry.FilePath), SkyrimRelease.SkyrimSE);

        var header = mod.ModHeader;

        return JsonSerializer.Serialize(new
        {
            plugin = entry.FileName,
            entry.Source,
            path = entry.FilePath,
            loadOrderIndex = entry.Index,
            author = header.Author,
            description = header.Description,
            headerVersion = header.Stats.Version,
            recordAndGroupCount = header.Stats.NumRecords,
            nextFormId = header.Stats.NextFormID,
            flags = header.Flags.ToString(),
            masters = header.MasterReferences
                .Select(m => m.Master.FileName.ToString())
                .ToArray(),
        }, Json);
    });

    internal static string ResolveRoot(string? mo2Root)
    {
        var root = mo2Root ?? Environment.GetEnvironmentVariable("MO2_ROOT");
        if (!string.IsNullOrWhiteSpace(root)) return root;

        // Fallback 1: if this server lives inside a portable MO2 folder,
        // walk up from the executable location until we find ModOrganizer.ini.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModOrganizer.ini"))) return dir.FullName;
        }

        // Fallback 2: instance installs (MO2's default) keep their data under
        // %LOCALAPPDATA%\ModOrganizer\<instance>. Auto-use a single instance; if there
        // are several, make the tester pick rather than guessing wrong. (AUDIT H3.)
        var instances = Mo2Paths.FindLocalInstances();
        if (instances.Count == 1) return instances[0].Path;
        if (instances.Count > 1)
        {
            throw new ToolInputException("mo2_root_ambiguous",
                "Several MO2 instances were found under %LOCALAPPDATA%\\ModOrganizer. Set MO2_ROOT " +
                "(or pass mo2Root) to the one you want: " +
                string.Join(", ", instances.Select(i => $"'{i.Name}' ({i.Path})")) + ".");
        }

        throw new ToolInputException("mo2_root_not_found",
            "No MO2 root folder given and none auto-detected. Pass mo2Root, set the MO2_ROOT " +
            "environment variable (a portable folder containing ModOrganizer.ini, or " +
            "%LOCALAPPDATA%\\ModOrganizer\\<instance> for an instance install), or place this server " +
            "inside the MO2 folder.");
    }
}
