using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyrimModdingMcp.Engine;
using SkyrimModdingMcp.Mo2;

namespace SkyrimModdingMcp.Tools;

[McpServerToolType]
public static class ConflictTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    /// <summary>
    /// Supported record types. Each maps to a top-level group on the Skyrim mod getter.
    /// Deliberately a curated set of the groups modders actually patch — extend as needed.
    /// </summary>
    private static readonly (string Name, string[] Aliases,
        Func<ISkyrimModGetter, IEnumerable<IMajorRecordGetter>> Records)[] Kinds =
    [
        ("Weapon", ["weapons", "weap"], m => m.Weapons),
        ("Armor", ["armors", "armo"], m => m.Armors),
        ("Npc", ["npcs", "actor", "actors", "npc_"], m => m.Npcs),
        ("Race", ["races"], m => m.Races),
        ("Spell", ["spells", "spel"], m => m.Spells),
        ("Perk", ["perks"], m => m.Perks),
        ("Book", ["books"], m => m.Books),
        ("Ingestible", ["potion", "potions", "alch", "ingestibles"], m => m.Ingestibles),
        ("Ingredient", ["ingredients", "ingr"], m => m.Ingredients),
        ("MiscItem", ["misc", "miscitems"], m => m.MiscItems),
        ("Ammunition", ["ammo", "ammunitions"], m => m.Ammunitions),
        ("Container", ["containers", "cont"], m => m.Containers),
        ("Faction", ["factions", "fact"], m => m.Factions),
        ("Keyword", ["keywords", "kywd"], m => m.Keywords),
        ("LeveledItem", ["leveledlist", "leveledlists", "lvli", "leveleditems"], m => m.LeveledItems),
        ("LeveledNpc", ["lvln", "levelednpcs"], m => m.LeveledNpcs),
        ("MagicEffect", ["mgef", "magiceffects"], m => m.MagicEffects),
        ("ObjectEffect", ["enchantment", "enchantments", "ench", "objecteffects"], m => m.ObjectEffects),
        ("Quest", ["quests", "qust"], m => m.Quests),
        ("Light", ["lights", "ligh"], m => m.Lights),
    ];

    private static readonly Dictionary<string,
        (string Name, Func<ISkyrimModGetter, IEnumerable<IMajorRecordGetter>> Records)> KindLookup =
        BuildLookup();

    private static Dictionary<string, (string, Func<ISkyrimModGetter, IEnumerable<IMajorRecordGetter>>)> BuildLookup()
    {
        var lookup = new Dictionary<string, (string, Func<ISkyrimModGetter, IEnumerable<IMajorRecordGetter>>)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var (name, aliases, records) in Kinds)
        {
            lookup[name] = (name, records);
            foreach (var alias in aliases) lookup[alias] = (name, records);
        }

        return lookup;
    }

    [McpServerTool(Name = "list_record_types")]
    [Description("Lists the record types get_conflicts can scan (weapons, armor, NPCs, leveled lists, etc.).")]
    public static string ListRecordTypes()
    {
        return JsonSerializer.Serialize(new
        {
            recordTypes = Kinds.Select(k => new { name = k.Name, aliases = k.Aliases }),
        }, Json);
    }

    [McpServerTool(Name = "get_conflicts")]
    [Description(
        "Finds record-level conflicts for one record type across the whole load order: records that " +
        "more than one plugin defines or overrides. The last override in load order wins in-game. " +
        "Note: this reports override CHAINS, including overrides that are identical to the original " +
        "(harmless ITMs) — field-level diffing comes later. First call loads all plugins and may take " +
        "a minute on large modlists; results are cached afterwards. Read-only.")]
    public static string GetConflicts(
        [Description("Record type to scan, e.g. 'weapon', 'armor', 'npc', 'leveledItem'. See list_record_types.")]
        string recordType,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Only show conflicts that involve this plugin (file name, e.g. 'Lux Via.esp').")]
        string? plugin = null,
        [Description("Only show conflicts whose editor ID contains this text (case-insensitive).")]
        string? editorIdFilter = null,
        [Description("Skip this many conflicts (paging).")]
        int offset = 0,
        [Description("Maximum conflicts to return. 0 = no limit.")]
        int limit = 100,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false)
    {
        if (!KindLookup.TryGetValue(recordType.Trim(), out var kind))
        {
            throw new ArgumentException(
                $"Unknown record type '{recordType}'. Supported: " +
                string.Join(", ", Kinds.Select(k => k.Name)) + ". See list_record_types for aliases.");
        }

        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        // FormKey -> every plugin that defines or overrides it, in load order.
        var occurrences = new Dictionary<FormKey, List<(string Plugin, string? EditorId)>>();

        foreach (var loaded in loadOrder.Plugins)
        {
            foreach (var record in kind.Records(loaded.Mod))
            {
                if (!occurrences.TryGetValue(record.FormKey, out var list))
                {
                    list = [];
                    occurrences[record.FormKey] = list;
                }

                list.Add((loaded.Entry.FileName, record.EditorID));
            }
        }

        IEnumerable<KeyValuePair<FormKey, List<(string Plugin, string? EditorId)>>> conflicts =
            occurrences.Where(kv => kv.Value.Count > 1);

        if (!string.IsNullOrEmpty(plugin))
        {
            conflicts = conflicts.Where(kv => kv.Value.Any(
                o => o.Plugin.Equals(plugin, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrEmpty(editorIdFilter))
        {
            conflicts = conflicts.Where(kv => kv.Value.Any(
                o => o.EditorId?.Contains(editorIdFilter, StringComparison.OrdinalIgnoreCase) == true));
        }

        var matched = conflicts
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key.ToString(), StringComparer.Ordinal)
            .ToList();

        var page = limit > 0
            ? matched.Skip(offset).Take(limit).ToList()
            : matched.Skip(offset).ToList();

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            recordType = kind.Name,
            pluginsScanned = loadOrder.Plugins.Count,
            pluginLoadErrors = loadOrder.LoadErrors.Count,
            loadErrorSample = loadOrder.LoadErrors.Take(10),
            totalRecords = occurrences.Count,
            conflictingRecords = matched.Count,
            returned = page.Count,
            offset,
            conflicts = page.Select(kv => new
            {
                formKey = kv.Key.ToString(),
                editorId = kv.Value.LastOrDefault(o => o.EditorId is not null).EditorId,
                definedIn = kv.Key.ModKey.FileName.ToString(),
                overrideChain = kv.Value.Select(o => o.Plugin),
                winner = kv.Value[^1].Plugin,
                overrideCount = kv.Value.Count,
            }),
        }, Json);
    }
}
