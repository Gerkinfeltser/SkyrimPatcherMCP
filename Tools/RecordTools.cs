using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using SkyrimPatcherMcp.Engine;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

[McpServerToolType]
public static class RecordTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — saves agent tokens

    [McpServerTool(Name = "search_records")]
    [Description(
        "Finds records by name or editor ID — the entry point for going from plain language ('iron sword') " +
        "to a concrete FormKey. Searches one record type across the whole load order, matching the query as " +
        "a case-insensitive substring of the editor ID or in-game name. Returns FormKeys ready to pass to " +
        "read_record, diff_record, or create_patch. Read-only.")]
    public static string SearchRecords(
        [Description("Record type to search, e.g. 'weapon', 'npc'. See list_record_types.")]
        string recordType,
        [Description("Text to find in the editor ID or in-game name (case-insensitive substring). Example: 'iron sword'.")]
        string query,
        [Description("Only return records that this plugin defines or overrides (file name, e.g. 'Requiem.esp').")]
        string? plugin = null,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Skip this many results (paging).")]
        int offset = 0,
        [Description("Maximum results to return. 0 = no limit.")]
        int limit = 50,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("search_records", () =>
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            throw new ToolInputException("invalid_input",
                "query must not be empty — use get_conflicts or list_load_order to browse broadly.");
        }

        var kind = RecordTypeRegistry.Resolve(recordType);
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        // FormKey -> aggregated info across the chain (iterated in load order, so 'last wins').
        var found = new Dictionary<FormKey, (string? EditorId, string? Name, string Winner, int Overrides, bool InPlugin)>();

        foreach (var loaded in loadOrder.Plugins)
        {
            foreach (var candidate in kind.Records(loaded.Mod))
            {
                var name = GetName(candidate);
                var editorId = candidate.EditorID;

                found.TryGetValue(candidate.FormKey, out var existing);
                var inPlugin = existing.InPlugin ||
                    (plugin is not null &&
                     loaded.Entry.FileName.Equals(plugin, StringComparison.OrdinalIgnoreCase));

                found[candidate.FormKey] = (
                    editorId ?? existing.EditorId,
                    name ?? existing.Name,
                    loaded.Entry.FileName,
                    existing.Overrides + 1,
                    inPlugin);
            }
        }

        var matched = found
            .Where(kv =>
                kv.Value.EditorId?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
                kv.Value.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) == true)
            .Where(kv => plugin is null || kv.Value.InPlugin)
            .OrderBy(kv => kv.Value.EditorId ?? kv.Value.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var page = limit > 0
            ? matched.Skip(offset).Take(limit).ToList()
            : matched.Skip(offset).ToList();

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            recordType = kind.Name,
            query,
            matched = matched.Count,
            returned = page.Count,
            offset,
            results = page.Select(kv => new
            {
                formKey = kv.Key.ToString(),
                editorId = kv.Value.EditorId,
                name = kv.Value.Name,
                definedIn = kv.Key.ModKey.FileName.ToString(),
                winner = kv.Value.Winner,
                overrideCount = kv.Value.Overrides,
                hasConflicts = kv.Value.Overrides > 1,
            }),
        }, Json);
    });

    [McpServerTool(Name = "read_record")]
    [Description(
        "Reads one record and returns ALL of its fields as rendered values — the quick way to inspect what " +
        "a record actually contains. By default reads the version that wins in-game (the last override); " +
        "pass fromPlugin to read a specific plugin's version instead. Identify the record by FormKey " +
        "('012EB7:Skyrim.esm') or exact editor ID. Read-only.")]
    public static string ReadRecord(
        [Description("Record type, e.g. 'weapon', 'npc'. See list_record_types.")]
        string recordType,
        [Description("The record: a FormKey like '012EB7:Skyrim.esm' or an exact editor ID.")]
        string record,
        [Description("Read this plugin's version instead of the winning override (file name, e.g. 'Requiem.esp').")]
        string? fromPlugin = null,
        [Description("Include fields whose value is null (omitted by default to keep output small).")]
        bool includeNullFields = false,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("read_record", () =>
    {
        var kind = RecordTypeRegistry.Resolve(recordType);
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        var chain = RecordResolver.FindChain(loadOrder, kind, record);

        (string Plugin, IMajorRecordGetter Record) chosen;
        if (fromPlugin is null)
        {
            chosen = chain[^1];
        }
        else
        {
            chosen = chain.LastOrDefault(c =>
                c.Plugin.Equals(fromPlugin, StringComparison.OrdinalIgnoreCase));

            if (chosen.Record is null)
            {
                throw new ToolInputException("plugin_not_found",
                    $"Plugin '{fromPlugin}' does not touch this record. " +
                    $"Chain: {string.Join(" -> ", chain.Select(c => c.Plugin))}");
            }
        }

        var fields = RecordDiffer.RenderRecord(kind.GetterInterface, chosen.Record, includeNullFields);

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            recordType = kind.Name,
            formKey = chosen.Record.FormKey.ToString(),
            editorId = chosen.Record.EditorID,
            readFrom = chosen.Plugin,
            isWinningVersion = chosen.Plugin == chain[^1].Plugin,
            overrideChain = chain.Select(c => c.Plugin),
            fieldCount = fields.Count,
            fields = fields.Select(f => new { field = f.Field, value = f.Value }),
        }, Json);
    });

    [McpServerTool(Name = "compare_records")]
    [Description(
        "Side-by-side field comparison of TWO DIFFERENT records of the same type — e.g. a newly added " +
        "helmet vs a well-integrated one, to see exactly which tags/stats the new item lacks. Reads each " +
        "record's winning (final in-game) version and returns only the fields whose values differ. " +
        "Complements diff_record, which compares versions of ONE record across its override chain. Read-only.")]
    public static string CompareRecords(
        [Description("Record type of both records, e.g. 'armor'. See list_record_types.")]
        string recordType,
        [Description("First record: FormKey or exact editor ID.")]
        string recordA,
        [Description("Second record: FormKey or exact editor ID.")]
        string recordB,
        [Description("Also list the fields whose values match (omitted by default).")]
        bool includeMatching = false,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("compare_records", () =>
    {
        var kind = RecordTypeRegistry.Resolve(recordType);
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        var a = RecordResolver.FindChain(loadOrder, kind, recordA)[^1];
        var b = RecordResolver.FindChain(loadOrder, kind, recordB)[^1];

        if (a.Record.FormKey == b.Record.FormKey)
        {
            throw new ArgumentException(
                "Both identifiers resolve to the same record — use diff_record to compare its versions across plugins.");
        }

        // RenderRecord uses a deterministic property order, so the two lists align 1:1.
        var fieldsA = RecordDiffer.RenderRecord(kind.GetterInterface, a.Record, includeNullFields: true);
        var fieldsB = RecordDiffer.RenderRecord(kind.GetterInterface, b.Record, includeNullFields: true);

        var differing = new List<object>();
        var matching = new List<object>();

        foreach (var (fa, fb) in fieldsA.Zip(fieldsB))
        {
            if (string.Equals(fa.Value, fb.Value, StringComparison.Ordinal))
            {
                if (includeMatching && fa.Value != "null")
                {
                    matching.Add(new { field = fa.Field, value = fa.Value });
                }
            }
            else
            {
                differing.Add(new { field = fa.Field, a = fa.Value, b = fb.Value });
            }
        }

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            recordType = kind.Name,
            a = new { formKey = a.Record.FormKey.ToString(), editorId = a.Record.EditorID, winningPlugin = a.Plugin },
            b = new { formKey = b.Record.FormKey.ToString(), editorId = b.Record.EditorID, winningPlugin = b.Plugin },
            differingFieldCount = differing.Count,
            matchingFieldCount = fieldsA.Count - differing.Count,
            differingFields = differing,
            matchingFields = includeMatching ? matching : null,
        }, Json);
    });

    internal static string? GetName(IMajorRecordGetter record)
    {
        try
        {
            return record switch
            {
                ITranslatedNamedGetter translated => translated.Name?.String,
                INamedGetter named => named.Name,
                _ => null,
            };
        }
        catch
        {
            // Lazy binary parse of a malformed subrecord must not kill the whole search.
            return null;
        }
    }
}
