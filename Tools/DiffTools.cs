using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using SkyrimPatcherMcp.Engine;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

[McpServerToolType]
public static class DiffTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — saves agent tokens

    [McpServerTool(Name = "diff_record")]
    [Description(
        "Field-level diff of one record across its whole override chain. Shows which plugins actually " +
        "change the record (vs identical/ITM overrides), which fields they change, every value transition " +
        "in load order, and which plugin the final in-game value comes from. This is the ground truth for " +
        "deciding what a conflict-resolution patch should carry forward. Read-only.")]
    public static string DiffRecord(
        [Description("Record type, e.g. 'weapon', 'npc'. See list_record_types.")]
        string recordType,
        [Description("The record: either a FormKey like '012EB7:Skyrim.esm' or an editor ID like 'IronSword'.")]
        string record,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("diff_record", () =>
    {
        var kind = RecordTypeRegistry.Resolve(recordType);
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        var chain = RecordResolver.FindChain(loadOrder, kind, record);
        var diff = RecordDiffer.Diff(kind.GetterInterface, chain);

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            recordType = kind.Name,
            formKey = chain[0].Record.FormKey.ToString(),
            editorId = chain.Select(c => c.Record.EditorID).LastOrDefault(id => id is not null),
            definedIn = chain[0].Record.FormKey.ModKey.FileName.ToString(),
            overrideChain = chain.Select(c => c.Plugin),
            winner = chain[^1].Plugin,
            isRealConflict = diff.ChangedFields.Count > 0 && chain.Count > 1,
            identicalOverrides = diff.IdenticalOverrides,
            changedFieldCount = diff.ChangedFields.Count,
            changedFields = diff.ChangedFields.Select(f => new
            {
                field = f.Field,
                // First entry is the defining plugin's base value; the rest are actual changes.
                transitions = f.Changes.Select(c => new { plugin = c.Plugin, value = c.Value }),
                winnerPlugin = f.WinnerPlugin,
                winnerValue = f.WinnerValue,
            }),
        }, Json);
    });
}
