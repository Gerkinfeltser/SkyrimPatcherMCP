using System.ComponentModel;
using System.Runtime.CompilerServices;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyrimPatcherMcp.Engine;

/// <summary>One entry to put into a leveled list being created: what it points at, and the level/count gate.</summary>
public sealed class LeveledEntrySpec
{
    [Description("What this entry points at: a FormKey ('05ACE4:Skyrim.esm') or exact editor ID. " +
                 "For a LeveledItem this is an item (or another LeveledItem as a sublist); for a " +
                 "LeveledNpc it is an NPC, leveled NPC, or NPC spawn.")]
    public required string Reference { get; set; }

    [Description("Minimum player level at which this entry can be selected. 1 = always available. Default 1.")]
    public int Level { get; set; } = 1;

    [Description("How many copies are produced when this entry is selected. Default 1.")]
    public int Count { get; set; } = 1;
}

/// <summary>One entry of a leveled list as read.</summary>
public sealed record LeveledEntryView(
    ResolvedRef Reference, int Level, int Count, bool IsSublist, bool HasExtraData);

/// <summary>A whole leveled list decoded from a LVLI/LVLN record.</summary>
public sealed record LeveledListView(
    string ListType,
    string FormKey,
    string? EditorId,
    string DefinedIn,
    string WinningPlugin,
    int OverrideCount,
    double ChanceNonePercent,
    IReadOnlyList<string> Flags,
    ResolvedRef? Global,
    int EntryCount,
    IReadOnlyList<LeveledEntryView> Entries);

/// <summary>A concrete leaf reached by flattening all the nested sublists of a leveled list.</summary>
public sealed record FlattenedLeaf(ResolvedRef Item, int MinLevel, string Path);

/// <summary>One problem found by <see cref="LeveledListEngine.Audit"/>.</summary>
public sealed record AuditFinding(
    string ListType, string FormKey, string? EditorId, string WinningPlugin, string Issue, string Detail);

public static class LeveledListEngine
{
    public const string ItemKind = "LeveledItem";
    public const string NpcKind = "LeveledNpc";

    private const int MaxFlattenDepth = 64;

    private static readonly ConditionalWeakTable<LoadedLoadOrder, ILinkCache> CacheTable = new();

    private static ILinkCache LinkCache(LoadedLoadOrder loadOrder) =>
        CacheTable.GetValue(loadOrder, lo => lo.Plugins.Select(p => p.Mod).ToImmutableLinkCache());

    public static LeveledListView Decode(
        LoadedLoadOrder loadOrder, IMajorRecordGetter list,
        string definedIn, string winningPlugin, int overrideCount)
    {
        var (chanceNone, flags, globalKey, raw) = Read(list);
        var entries = raw.Select(e =>
        {
            var key = e.Reference;
            return new LeveledEntryView(
                RecipeEngine.Resolve(loadOrder, key),
                e.Level, e.Count,
                IsSublist(loadOrder, list, key),
                e.HasExtraData);
        }).ToList();

        return new LeveledListView(
            ListType(list),
            list.FormKey.ToString(),
            list.EditorID,
            definedIn,
            winningPlugin,
            overrideCount,
            Math.Round(chanceNone * 100, 2),
            FlagNames(list, flags),
            globalKey.IsNull ? null : RecipeEngine.Resolve(loadOrder, globalKey),
            entries.Count,
            entries);
    }

    public static IReadOnlyList<FlattenedLeaf> Flatten(LoadedLoadOrder loadOrder, IMajorRecordGetter list)
    {
        var leaves = new List<FlattenedLeaf>();
        var onPath = new HashSet<FormKey>();
        Walk(loadOrder, list, list.EditorID ?? list.FormKey.ToString(), 0, 0, leaves, onPath);
        return leaves;
    }

    private static void Walk(
        LoadedLoadOrder loadOrder, IMajorRecordGetter list, string path, int inheritedLevel,
        int depth, List<FlattenedLeaf> leaves, HashSet<FormKey> onPath)
    {
        if (depth >= MaxFlattenDepth)
        {
            leaves.Add(new FlattenedLeaf(
                new ResolvedRef(list.FormKey.ToString(), list.EditorID, null), inheritedLevel,
                path + " -> [max depth reached]"));
            return;
        }

        if (!onPath.Add(list.FormKey))
        {
            leaves.Add(new FlattenedLeaf(
                new ResolvedRef(list.FormKey.ToString(), list.EditorID, null), inheritedLevel,
                path + " -> [CIRCULAR]"));
            return;
        }

        foreach (var e in Read(list).Entries)
        {
            var level = Math.Max(inheritedLevel, e.Level);
            var label = (RecipeEngine.Resolve(loadOrder, e.Reference).EditorId ?? e.Reference.ToString());

            if (TryResolveSublist(loadOrder, list, e.Reference, out var sub))
            {
                Walk(loadOrder, sub!, $"{path} -> {label}", level, depth + 1, leaves, onPath);
            }
            else
            {
                leaves.Add(new FlattenedLeaf(RecipeEngine.Resolve(loadOrder, e.Reference), level, path));
            }
        }

        onPath.Remove(list.FormKey);
    }

    public static IReadOnlyList<AuditFinding> Audit(LoadedLoadOrder loadOrder, int maxDepth)
    {
        var findings = new List<AuditFinding>();
        var cache = LinkCache(loadOrder);

        foreach (var kindName in new[] { ItemKind, NpcKind })
        {
            var kind = RecordTypeRegistry.Resolve(kindName);
            foreach (var (plugin, winner) in Winners(loadOrder, kind))
            {
                List<(FormKey Reference, int Level, int Count, bool HasExtraData)> entries;
                try
                {
                    entries = Read(winner).Entries;
                }
                catch (Exception ex)
                {
                    findings.Add(new AuditFinding(kindName, winner.FormKey.ToString(), winner.EditorID,
                        plugin, "unreadable", $"entries could not be parsed: {ex.Message}"));
                    continue;
                }

                if (entries.Count == 0)
                {
                    findings.Add(new AuditFinding(kindName, winner.FormKey.ToString(), winner.EditorID,
                        plugin, "empty", "list has no entries — nothing can drop/spawn from it"));
                }

                foreach (var e in entries)
                {
                    if (e.Reference.IsNull)
                    {
                        findings.Add(new AuditFinding(kindName, winner.FormKey.ToString(), winner.EditorID,
                            plugin, "null_reference", "an entry points at a null reference"));
                    }
                    else if (!cache.TryResolve<ISkyrimMajorRecordGetter>(e.Reference, out _))
                    {
                        findings.Add(new AuditFinding(kindName, winner.FormKey.ToString(), winner.EditorID,
                            plugin, "dangling_reference",
                            $"entry reference {e.Reference} does not resolve in the load order"));
                    }
                }

                var (circular, depth) = DepthCheck(loadOrder, winner);
                if (circular)
                {
                    findings.Add(new AuditFinding(kindName, winner.FormKey.ToString(), winner.EditorID,
                        plugin, "circular_nesting", "the list eventually references itself through its sublists"));
                }
                else if (depth > maxDepth)
                {
                    findings.Add(new AuditFinding(kindName, winner.FormKey.ToString(), winner.EditorID,
                        plugin, "deep_nesting", $"sublist nesting is {depth} levels deep (threshold {maxDepth})"));
                }
            }
        }

        return findings;
    }

    private static (bool Circular, int Depth) DepthCheck(LoadedLoadOrder loadOrder, IMajorRecordGetter list)
    {
        var circular = false;
        var max = 0;
        var onPath = new HashSet<FormKey>();

        void Descend(IMajorRecordGetter node, int depth)
        {
            if (circular || depth > MaxFlattenDepth) return;
            max = Math.Max(max, depth);
            if (!onPath.Add(node.FormKey)) { circular = true; return; }

            foreach (var e in Read(node).Entries)
            {
                if (TryResolveSublist(loadOrder, list, e.Reference, out var sub))
                {
                    Descend(sub!, depth + 1);
                }
            }

            onPath.Remove(node.FormKey);
        }

        Descend(list, 0);
        return (circular, max);
    }

    public static IEnumerable<(string Plugin, IMajorRecordGetter Record)> Winners(
        LoadedLoadOrder loadOrder, RecordKind kind)
    {
        var winners = new Dictionary<FormKey, (string Plugin, IMajorRecordGetter Record)>();
        foreach (var loaded in loadOrder.Plugins)
        {
            foreach (var record in kind.Records(loaded.Mod))
            {
                winners[record.FormKey] = (loaded.Entry.FileName, record);
            }
        }

        return winners.Values;
    }

    private static bool IsSublist(LoadedLoadOrder loadOrder, IMajorRecordGetter parent, FormKey key) =>
        TryResolveSublist(loadOrder, parent, key, out _);

    private static bool TryResolveSublist(
        LoadedLoadOrder loadOrder, IMajorRecordGetter parent, FormKey key, out IMajorRecordGetter? sub)
    {
        sub = null;
        if (key.IsNull) return false;

        try
        {
            if (parent is ILeveledItemGetter && LinkCache(loadOrder).TryResolve<ILeveledItemGetter>(key, out var li))
            {
                sub = li;
                return true;
            }

            if (parent is ILeveledNpcGetter && LinkCache(loadOrder).TryResolve<ILeveledNpcGetter>(key, out var ln))
            {
                sub = ln;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    public static string ListType(IMajorRecordGetter list) => list switch
    {
        ILeveledItemGetter => ItemKind,
        ILeveledNpcGetter => NpcKind,
        _ => list.GetType().Name,
    };

    private static (double ChanceNone, int Flags, FormKey Global,
        List<(FormKey Reference, int Level, int Count, bool HasExtraData)> Entries) Read(IMajorRecordGetter list)
    {
        var entries = new List<(FormKey, int, int, bool)>();

        switch (list)
        {
            case ILeveledItemGetter li:
                foreach (var e in li.Entries ?? Enumerable.Empty<ILeveledItemEntryGetter>())
                {
                    entries.Add((e.Data?.Reference.FormKey ?? FormKey.Null,
                        e.Data?.Level ?? 0, e.Data?.Count ?? 0, e.ExtraData is not null));
                }

                return ((double)li.ChanceNone, (int)li.Flags, li.Global.FormKey, entries);

            case ILeveledNpcGetter ln:
                foreach (var e in ln.Entries ?? Enumerable.Empty<ILeveledNpcEntryGetter>())
                {
                    entries.Add((e.Data?.Reference.FormKey ?? FormKey.Null,
                        e.Data?.Level ?? 0, e.Data?.Count ?? 0, e.ExtraData is not null));
                }

                return ((double)ln.ChanceNone, (int)ln.Flags, ln.Global.FormKey, entries);

            default:
                throw new ToolInputException("invalid_input",
                    $"{list.FormKey} is not a leveled list (got {list.GetType().Name}).");
        }
    }

    private static IReadOnlyList<string> FlagNames(IMajorRecordGetter list, int flags)
    {
        var names = new List<string>();
        var enumType = list is ILeveledItemGetter ? typeof(LeveledItem.Flag) : typeof(LeveledNpc.Flag);
        foreach (var value in Enum.GetValues(enumType))
        {
            var bit = Convert.ToInt32(value);
            if (bit != 0 && (flags & bit) == bit) names.Add(value.ToString()!);
        }

        return names;
    }
}
