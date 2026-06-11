using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace SkyrimModdingMcp.Engine;

public static class RecordResolver
{
    /// <summary>
    /// Finds one record's full override chain across the load order, identified by
    /// FormKey ("012EB7:Skyrim.esm") or exact editor ID. Throws with actionable
    /// messages when nothing matches or an editor ID is ambiguous.
    /// </summary>
    public static List<(string Plugin, IMajorRecordGetter Record)> FindChain(
        LoadedLoadOrder loadOrder, RecordKind kind, string identifier)
    {
        var byEditorId = !FormKey.TryFactory(identifier, out var targetKey);
        var chain = new List<(string Plugin, IMajorRecordGetter Record)>();

        foreach (var loaded in loadOrder.Plugins)
        {
            foreach (var candidate in kind.Records(loaded.Mod))
            {
                var matches = byEditorId
                    ? string.Equals(candidate.EditorID, identifier, StringComparison.OrdinalIgnoreCase)
                    : candidate.FormKey == targetKey;

                if (matches) chain.Add((loaded.Entry.FileName, candidate));
            }
        }

        if (chain.Count == 0)
        {
            throw new ArgumentException(
                $"No {kind.Name} record matching '{identifier}' found in the load order. " +
                "Use a FormKey ('012EB7:Skyrim.esm') or an exact editor ID.");
        }

        var distinctKeys = chain.Select(c => c.Record.FormKey).Distinct().ToList();
        if (distinctKeys.Count > 1)
        {
            throw new ArgumentException(
                $"Editor ID '{identifier}' matches {distinctKeys.Count} different records: " +
                string.Join(", ", distinctKeys.Select(k => k.ToString())) +
                ". Re-run with one of these FormKeys.");
        }

        return chain;
    }
}
