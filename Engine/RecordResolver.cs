using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;

namespace SkyrimPatcherMcp.Engine;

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

        // A ':' means the caller meant a FormKey ("012EB7:Skyrim.esm"); if it failed
        // to parse it's malformed, not an editor ID — say so explicitly rather than
        // searching for an editor ID that will never match. (AUDIT M4.)
        if (byEditorId && identifier.Contains(':'))
        {
            throw new ToolInputException("bad_formkey",
                $"'{identifier}' is not a valid FormKey. Expected 'XXXXXX:Plugin.esp' " +
                "(6 hex digits, a colon, then the defining plugin's file name), " +
                "e.g. '012EB7:Skyrim.esm'. Or pass an exact editor ID with no colon.");
        }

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
            throw new ToolInputException("record_not_found",
                $"No {kind.Name} record matching '{identifier}' found in the load order. " +
                "Use a FormKey ('012EB7:Skyrim.esm') or an exact editor ID.");
        }

        var distinctKeys = chain.Select(c => c.Record.FormKey).Distinct().ToList();
        if (distinctKeys.Count > 1)
        {
            throw new ToolInputException("ambiguous_editor_id",
                $"Editor ID '{identifier}' matches {distinctKeys.Count} different records: " +
                string.Join(", ", distinctKeys.Select(k => k.ToString())) +
                ". Re-run with one of these FormKeys.");
        }

        return chain;
    }
}
