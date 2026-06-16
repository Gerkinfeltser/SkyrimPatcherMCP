using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyrimPatcherMcp.Engine;

/// <summary>Where a placement sits: its cell and (for exterior cells) its worldspace.</summary>
public sealed record PlacedLocation(
    string CellFormKey,
    string? CellEditorId,
    string? CellName,
    bool Interior,
    int? GridX,
    int? GridY,
    string? WorldspaceFormKey,
    string? WorldspaceEditorId,
    string? WorldspaceName);

/// <summary>One placed reference found in the world.</summary>
public sealed record PlacedHit(
    string Kind,
    FormKey PlacementKey,
    FormKey BaseKey,
    PlacedLocation Location,
    (float X, float Y, float Z)? Position,
    bool InitiallyDisabled,
    string ReadFromPlugin);

public static class WorldspaceEngine
{
    /// <summary>Record header flag: Initially Disabled (the reference never spawns).</summary>
    public const int InitiallyDisabledFlag = 0x800;

    public static IEnumerable<PlacedHit> Enumerate(
        ISkyrimModGetter mod, string plugin, bool includeObjects, bool includeNpcs)
    {
        foreach (var block in mod.Cells.Records)
        {
            foreach (var sub in block.SubBlocks)
            {
                foreach (var cell in sub.Cells)
                {
                    foreach (var hit in FromCell(cell, worldspace: null, plugin, includeObjects, includeNpcs))
                    {
                        yield return hit;
                    }
                }
            }
        }

        foreach (var ws in mod.Worldspaces)
        {
            if (ws.TopCell is { } top)
            {
                foreach (var hit in FromCell(top, ws, plugin, includeObjects, includeNpcs))
                {
                    yield return hit;
                }
            }

            foreach (var block in ws.SubCells)
            {
                foreach (var sub in block.Items)
                {
                    foreach (var cell in sub.Items)
                    {
                        foreach (var hit in FromCell(cell, ws, plugin, includeObjects, includeNpcs))
                        {
                            yield return hit;
                        }
                    }
                }
            }
        }
    }

    public static IReadOnlyList<PlacedHit> WinningPlacements(
        LoadedLoadOrder loadOrder, bool includeObjects, bool includeNpcs,
        FormKey? baseFilter = null, string? worldspaceFilter = null)
    {
        var winning = new Dictionary<FormKey, PlacedHit>();

        foreach (var loaded in loadOrder.Plugins)
        {
            foreach (var hit in Enumerate(loaded.Mod, loaded.Entry.FileName, includeObjects, includeNpcs))
            {
                if (baseFilter is { } b && hit.BaseKey != b) continue;
                if (worldspaceFilter is not null &&
                    !string.Equals(hit.Location.WorldspaceEditorId, worldspaceFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                winning[hit.PlacementKey] = hit;
            }
        }

        return winning.Values.ToList();
    }

    private static IEnumerable<PlacedHit> FromCell(
        ICellGetter cell, IWorldspaceGetter? worldspace, string plugin, bool includeObjects, bool includeNpcs)
    {
        var location = LocationOf(cell, worldspace);

        foreach (var placed in Placements(cell))
        {
            var pos = placed.Placement is { } p ? (p.Position.X, p.Position.Y, p.Position.Z) : ((float, float, float)?)null;
            switch (placed)
            {
                case IPlacedObjectGetter obj when includeObjects:
                    yield return new PlacedHit("PlacedObject", obj.FormKey, obj.Base.FormKey, location,
                        pos, IsDisabled(obj), plugin);
                    break;
                case IPlacedNpcGetter npc when includeNpcs:
                    yield return new PlacedHit("PlacedNpc", npc.FormKey, npc.Base.FormKey, location,
                        pos, IsDisabled(npc), plugin);
                    break;
            }
        }
    }

    private static IEnumerable<IPlacedGetter> Placements(ICellGetter cell)
    {
        if (cell.Persistent is { } p)
        {
            foreach (var r in p) yield return r;
        }

        if (cell.Temporary is { } t)
        {
            foreach (var r in t) yield return r;
        }
    }

    private static PlacedLocation LocationOf(ICellGetter cell, IWorldspaceGetter? worldspace)
    {
        var interior = (cell.Flags & Cell.Flag.IsInteriorCell) != 0;
        var grid = cell.Grid?.Point;

        return new PlacedLocation(
            cell.FormKey.ToString(),
            cell.EditorID,
            SafeName(cell.Name?.String),
            interior,
            interior ? null : grid?.X,
            interior ? null : grid?.Y,
            worldspace?.FormKey.ToString(),
            worldspace?.EditorID,
            worldspace is null ? null : SafeName(worldspace.Name?.String));
    }

    private static bool IsDisabled(IMajorRecordGetter record) =>
        (record.MajorRecordFlagsRaw & InitiallyDisabledFlag) != 0;

    private static string? SafeName(string? name) => string.IsNullOrWhiteSpace(name) ? null : name;
}
