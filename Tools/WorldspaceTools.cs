using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyrimPatcherMcp.Engine;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

/// <summary>
/// Worldspace / cell placement tooling — the hand-placed half of distribution that lives in the
/// CELL/WRLD hierarchy rather than in leveled lists. find_world_placements answers "where in the
/// world is this object?", summarize_worldspace_footprint answers "what does this mod add to the
/// world?", and remove_from_world_placements non-destructively subtracts a mod's added placements
/// of a given object. All cell traversal is centralised in WorldspaceEngine.
/// </summary>
[McpServerToolType]
public static class WorldspaceTools
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // ------------------------------------------------------------------
    // find_world_placements
    // ------------------------------------------------------------------

    [McpServerTool(Name = "find_world_placements")]
    [Description(
        "Finds where a base object is actually PLACED in the world — the cell/worldspace references that " +
        "instantiate it — which find_references (leveled lists, containers, outfits) does not cover. For the " +
        "given base object (a static, furniture, container, NPC, etc.) it scans every interior and exterior " +
        "cell in the load order and returns each winning placement with its cell, worldspace, grid coords, " +
        "world position, and whether it is already Initially-Disabled. Filter by placement kind or " +
        "worldspace. Read-only. First call opens the whole load order and is slow on large modlists.")]
    public static string FindWorldPlacements(
        [Description("The base object whose placements to find: a FormKey ('000ED6:Skyrim.esm') or exact editor ID.")]
        string baseObject,
        [Description("Which placements: 'object', 'npc', or 'all' (DEFAULT).")]
        string placementTypes = "all",
        [Description("Limit to one worldspace by editor ID, e.g. 'Tamriel'. Omit for all worldspaces + interiors.")]
        string? worldspace = null,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Skip this many results (paging).")]
        int offset = 0,
        [Description("Maximum results to return. 0 = no limit.")]
        int limit = 100,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("find_world_placements", () =>
    {
        var (includeObjects, includeNpcs) = ParsePlacementTypes(placementTypes);
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        var baseKey = RecipeEngine.ResolveAnyFormKey(loadOrder, baseObject);
        var hits = WorldspaceEngine.WinningPlacements(loadOrder, includeObjects, includeNpcs, baseKey, worldspace);

        var ordered = hits
            .OrderBy(h => h.Location.WorldspaceEditorId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.Location.CellEditorId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var page = limit > 0 ? ordered.Skip(offset).Take(limit).ToList() : ordered.Skip(offset).ToList();

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            baseObject = baseKey.ToString(),
            placementTypes,
            worldspaceFilter = worldspace,
            totalPlacements = ordered.Count,
            countsByKind = ordered.GroupBy(h => h.Kind).ToDictionary(g => g.Key, g => g.Count()),
            initiallyDisabled = ordered.Count(h => h.InitiallyDisabled),
            returned = page.Count,
            offset,
            placements = page.Select(RenderHit),
        }, Json);
    });

    // ------------------------------------------------------------------
    // summarize_worldspace_footprint
    // ------------------------------------------------------------------

    [McpServerTool(Name = "summarize_worldspace_footprint")]
    [Description(
        "Summarizes a plugin's world placement footprint — 'what does this mod actually add to / change in " +
        "Tamriel?'. Walks the plugin's CELL/WRLD records and reports how many references it places, split " +
        "into NEW references it introduces vs OVERRIDES of existing ones, grouped by worldspace, with object/" +
        "NPC counts, distinct cell count, and sample placements. Optionally narrow to one worldspace. The " +
        "read-side companion to remove_from_world_placements and disable_plugin_placements. Read-only; first " +
        "call opens the whole load order.")]
    public static string SummarizeWorldspaceFootprint(
        [Description("The plugin to summarize (file name, e.g. 'MyCityMod.esp').")]
        string plugin,
        [Description("Which placements: 'object', 'npc', or 'all' (DEFAULT).")]
        string placementTypes = "all",
        [Description("Limit to one worldspace by editor ID, e.g. 'Tamriel'. Omit for all.")]
        string? worldspace = null,
        [Description("How many sample placements to include. Default 25.")]
        int samples = 25,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("summarize_worldspace_footprint", () =>
    {
        var (includeObjects, includeNpcs) = ParsePlacementTypes(placementTypes);
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        var source = loadOrder.Plugins.FirstOrDefault(p =>
                p.Entry.FileName.Equals(plugin, StringComparison.OrdinalIgnoreCase))
            ?? throw new ToolInputException("plugin_not_found",
                $"'{plugin}' is not an enabled, loadable plugin in the load order.");

        var pluginKey = source.Mod.ModKey;
        var hits = WorldspaceEngine.Enumerate(source.Mod, source.Entry.FileName, includeObjects, includeNpcs)
            .Where(h => worldspace is null ||
                        string.Equals(h.Location.WorldspaceEditorId, worldspace, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var newRefs = hits.Where(h => h.PlacementKey.ModKey == pluginKey).ToList();
        var overrides = hits.Where(h => h.PlacementKey.ModKey != pluginKey).ToList();

        var byWorldspace = hits
            .GroupBy(h => h.Location.Interior ? "(interiors)" : h.Location.WorldspaceEditorId ?? "(unknown worldspace)")
            .OrderByDescending(g => g.Count())
            .Select(g => new
            {
                worldspace = g.Key,
                total = g.Count(),
                newReferences = g.Count(h => h.PlacementKey.ModKey == pluginKey),
                overrides = g.Count(h => h.PlacementKey.ModKey != pluginKey),
                distinctCells = g.Select(h => h.Location.CellFormKey).Distinct().Count(),
            })
            .ToList();

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            plugin = source.Entry.FileName,
            placementTypes,
            worldspaceFilter = worldspace,
            totalPlacements = hits.Count,
            newReferences = newRefs.Count,
            overrides = overrides.Count,
            countsByKind = hits.GroupBy(h => h.Kind).ToDictionary(g => g.Key, g => g.Count()),
            distinctCells = hits.Select(h => h.Location.CellFormKey).Distinct().Count(),
            distinctWorldspaces = hits.Where(h => !h.Location.Interior)
                .Select(h => h.Location.WorldspaceEditorId).Distinct().Count(),
            byWorldspace,
            samplePlacements = hits.Take(Math.Max(0, samples)).Select(RenderHit),
        }, Json);
    });

    // ------------------------------------------------------------------
    // remove_from_world_placements
    // ------------------------------------------------------------------

    [McpServerTool(Name = "remove_from_world_placements")]
    [Description(
        "Subtracts world placements of a specific base object by setting Initially Disabled on every winning " +
        "placement that instantiates it — the targeted complement to disable_plugin_placements (which " +
        "disables a whole plugin's placements). Use it to remove just the clutter/spawns of one object that " +
        "a mod scattered across the world, optionally limited to the placements ORIGINATING in a given " +
        "sourcePlugin and/or one worldspace. Nothing is deleted: the references stay but never appear, so " +
        "masters and other patches are unaffected. The patch loads LATE to win. Dry-run by default, staging " +
        "folder only. AGENT NOTE: present the dry-run counts/samples and confirm scope before writing.")]
    public static string RemoveFromWorldPlacements(
        [Description("File name for the new patch, e.g. 'RemoveClutterBarrels.esp'.")]
        string patchName,
        [Description("The base object whose placements to disable: a FormKey or exact editor ID.")]
        string baseObject,
        [Description("Which placements: 'object', 'npc', or 'all' (DEFAULT).")]
        string placementTypes = "all",
        [Description("Only disable placements ORIGINATING in this plugin (file name). Omit to disable every winning placement of the object.")]
        string? sourcePlugin = null,
        [Description("Only disable placements in this worldspace (editor ID, e.g. 'Tamriel'). Omit for all.")]
        string? worldspace = null,
        [Description("If true (DEFAULT), nothing is written — returns counts and samples of what would be disabled.")]
        bool dryRun = true,
        [Description("Revise a patch previously created by this server: loads the existing .esp (installed or staged) as the base. Refused for plugins not authored by this server.")]
        bool updateExisting = false,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Allow overwriting an existing staged file with the same name (a timestamped backup is made first).")]
        bool overwriteExisting = false,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => PatchTools.RunWrite("remove_from_world_placements", () =>
    {
        var (includeObjects, includeNpcs) = ParsePlacementTypes(placementTypes);
        var patchTarget = PatchTools.PreparePatch(patchName, mo2Root, profile, reload, updateExisting);
        var loadOrder = patchTarget.LoadOrder;
        var baseKey = RecipeEngine.ResolveAnyFormKey(loadOrder, baseObject);

        ModKey? sourceKey = null;
        if (sourcePlugin is not null)
        {
            var src = loadOrder.Plugins.FirstOrDefault(p =>
                    p.Entry.FileName.Equals(sourcePlugin, StringComparison.OrdinalIgnoreCase))
                ?? throw new ToolInputException("plugin_not_found",
                    $"'{sourcePlugin}' is not an enabled, loadable plugin in the load order.");
            sourceKey = src.Mod.ModKey;
        }

        var hits = WorldspaceEngine.WinningPlacements(loadOrder, includeObjects, includeNpcs, baseKey, worldspace)
            .Where(h => sourceKey is null || h.PlacementKey.ModKey == sourceKey)
            .ToList();

        var linkCache = loadOrder.LinkCache;
        var mod = patchTarget.BaseMod;

        var disabled = 0;
        var already = 0;
        var unresolved = 0;
        var samples = new List<object>();

        foreach (var hit in hits)
        {
            var state = hit.Kind == "PlacedObject"
                ? Disable<IPlacedObject, IPlacedObjectGetter>(linkCache, mod, hit.PlacementKey)
                : Disable<IPlacedNpc, IPlacedNpcGetter>(linkCache, mod, hit.PlacementKey);

            switch (state)
            {
                case DisableState.Disabled:
                    disabled++;
                    if (samples.Count < 25) samples.Add(RenderHit(hit));
                    break;
                case DisableState.Already: already++; break;
                case DisableState.Unresolved: unresolved++; break;
            }
        }

        var staging = PatchTools.WritePatch(patchTarget, patchName, dryRun, overwriteExisting);

        return JsonSerializer.Serialize(new
        {
            dryRun,
            staging.Written,
            staging.OutputPath,
            staging.BackupPath,
            patchName,
            mode = PatchTools.Mode(patchTarget),
            profile = loadOrder.ProfileName,
            baseObject = baseKey.ToString(),
            placementTypes,
            sourcePluginFilter = sourcePlugin,
            worldspaceFilter = worldspace,
            matchedPlacements = hits.Count,
            disabled,
            alreadyDisabled = already,
            unresolved,
            samples,
            userReview = dryRun ? new
            {
                instruction = "Show the user these counts and samples and confirm scope before writing — " +
                              "especially that the right object and the right source plugin/worldspace are targeted.",
            } : null,
            masterWarnings = staging.Warnings,
            nextSteps = staging.Written && !patchTarget.IsUpdate
                ? "Install the staged .esp in MO2 and place it LATE (after anything else overriding these placements), then verify in xEdit."
                : PatchTools.NextSteps(staging.Written, patchTarget),
        }, Json);
    });

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private enum DisableState { Disabled, Already, Unresolved }

    private static DisableState Disable<TMajor, TMajorGetter>(
        ILinkCache<ISkyrimMod, ISkyrimModGetter> linkCache, SkyrimMod patchMod, FormKey placementKey)
        where TMajor : class, IMajorRecord, TMajorGetter
        where TMajorGetter : class, IMajorRecordGetter
    {
        var context = linkCache.ResolveAllContexts<TMajor, TMajorGetter>(placementKey).FirstOrDefault();
        if (context is null)
        {
            return DisableState.Unresolved;
        }

        if ((context.Record.MajorRecordFlagsRaw & WorldspaceEngine.InitiallyDisabledFlag) != 0)
        {
            return DisableState.Already;
        }

        var overrideRecord = context.GetOrAddAsOverride(patchMod);

        // Update-mode idempotency: a previous version of this patch may already disable it.
        if ((overrideRecord.MajorRecordFlagsRaw & WorldspaceEngine.InitiallyDisabledFlag) != 0)
        {
            return DisableState.Already;
        }

        overrideRecord.MajorRecordFlagsRaw |= WorldspaceEngine.InitiallyDisabledFlag;
        return DisableState.Disabled;
    }

    private static (bool Objects, bool Npcs) ParsePlacementTypes(string placementTypes)
    {
        var objects = placementTypes.Equals("object", StringComparison.OrdinalIgnoreCase) ||
                      placementTypes.Equals("all", StringComparison.OrdinalIgnoreCase);
        var npcs = placementTypes.Equals("npc", StringComparison.OrdinalIgnoreCase) ||
                   placementTypes.Equals("all", StringComparison.OrdinalIgnoreCase);

        if (!objects && !npcs)
        {
            throw new ToolInputException("invalid_input",
                $"Unknown placementTypes '{placementTypes}'. Use 'object', 'npc', or 'all'.");
        }

        return (objects, npcs);
    }

    private static object RenderHit(PlacedHit h) => new
    {
        kind = h.Kind,
        placement = h.PlacementKey.ToString(),
        baseObject = h.BaseKey.ToString(),
        worldspace = h.Location.WorldspaceEditorId,
        cell = h.Location.CellEditorId,
        cellName = h.Location.CellName,
        cellFormKey = h.Location.CellFormKey,
        interior = h.Location.Interior,
        grid = h.Location.GridX is { } gx && h.Location.GridY is { } gy ? new { x = gx, y = gy } : null,
        position = h.Position is { } p ? new { x = p.X, y = p.Y, z = p.Z } : null,
        initiallyDisabled = h.InitiallyDisabled,
        readFromPlugin = h.ReadFromPlugin,
    };
}
