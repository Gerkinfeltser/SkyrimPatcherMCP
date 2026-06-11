using System.ComponentModel;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyrimModdingMcp.Engine;

/// <summary>One record the patch should carry, with optional per-field source selection.</summary>
public sealed class PatchRecordSpec
{
    [Description("Record type, e.g. 'weapon', 'npc'. See list_record_types.")]
    public required string RecordType { get; set; }

    [Description("The record: a FormKey like '012EB7:Skyrim.esm' or an exact editor ID.")]
    public required string Record { get; set; }

    [Description(
        "Optional field selections: field name (as shown by diff_record) -> plugin to take the value from, " +
        "e.g. {\"Name\": \"Mod A.esp\", \"Keywords\": \"Mod B.esp\"}. Omit to simply forward the winning " +
        "override unchanged (useful to re-assert a loser… not needed for the current winner).")]
    public Dictionary<string, string>? Fields { get; set; }
}

public sealed record AppliedField(string Field, string SourcePlugin, string ResultingValue);

public sealed record PatchedRecordPlan(
    string RecordType,
    string FormKey,
    string? EditorId,
    string BasedOnWinner,
    IReadOnlyList<AppliedField> AppliedFields);

/// <summary>
/// Builds an in-memory patch mod from record specs. Pure construction — file I/O,
/// dry-run handling, and backups live in the tool layer.
///
/// Per record: the winning override is pulled into the patch as-is, then each selected
/// field is copied from its chosen source plugin via that record type's Loqui
/// translation mask (single-field DeepCopyIn). The result is the standard "merge the
/// winners" conflict-resolution patch xEdit users build by hand.
/// </summary>
public static class PatchBuilder
{
    public static (SkyrimMod Mod, List<PatchedRecordPlan> Plan) Build(
        LoadedLoadOrder loadOrder, IReadOnlyList<PatchRecordSpec> specs, ModKey patchKey)
    {
        var mod = new SkyrimMod(patchKey, SkyrimRelease.SkyrimSE);
        mod.ModHeader.Author = "SkyrimModdingMcp";

        var plan = new List<PatchedRecordPlan>();

        foreach (var spec in specs)
        {
            var kind = RecordTypeRegistry.Resolve(spec.RecordType);
            var chain = RecordResolver.FindChain(loadOrder, kind, spec.Record);

            var winner = chain[^1];
            var target = kind.GetOrAddAsOverride(mod, winner.Record);

            var applied = new List<AppliedField>();

            if (spec.Fields is { Count: > 0 })
            {
                // Group by source plugin so each source needs only one masked copy.
                foreach (var bySource in spec.Fields.GroupBy(
                             f => f.Value, StringComparer.OrdinalIgnoreCase))
                {
                    var source = chain.LastOrDefault(c =>
                        c.Plugin.Equals(bySource.Key, StringComparison.OrdinalIgnoreCase));

                    if (source.Record is null)
                    {
                        throw new ArgumentException(
                            $"Plugin '{bySource.Key}' is not in the override chain of {spec.Record}. " +
                            $"Chain: {string.Join(" -> ", chain.Select(c => c.Plugin))}");
                    }

                    var fields = bySource.Select(f => f.Key).ToArray();
                    var mask = BuildTranslationMask(kind, fields);
                    kind.DeepCopyIn(target, source.Record, mask);

                    foreach (var field in fields)
                    {
                        applied.Add(new AppliedField(
                            field, source.Plugin, RenderField(kind, target, field)));
                    }
                }
            }

            plan.Add(new PatchedRecordPlan(
                kind.Name,
                target.FormKey.ToString(),
                target.EditorID,
                winner.Plugin,
                applied));
        }

        return (mod, plan);
    }

    /// <summary>
    /// Builds a translation mask with everything off except the requested fields.
    /// Mask members are public fields: plain bools for simple values, nested mask
    /// types (with an implicit bool conversion) for structured values.
    /// </summary>
    private static object BuildTranslationMask(RecordKind kind, IReadOnlyList<string> fields)
    {
        var maskType = kind.TranslationMaskType;
        // System.Activator spelled out: Mutagen.Bethesda.Skyrim.Activator (the ACTI record) shadows it.
        var mask = System.Activator.CreateInstance(maskType, args: [false, true])
            ?? throw new InvalidOperationException($"Could not create {maskType.Name}.");

        foreach (var field in fields)
        {
            var member = maskType.GetField(field, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new ArgumentException(
                    $"'{field}' is not a copyable field for {kind.Name}. Copyable fields: " +
                    string.Join(", ", maskType
                        .GetFields(BindingFlags.Public | BindingFlags.Instance)
                        .Select(f => f.Name)
                        .OrderBy(n => n, StringComparer.Ordinal)));

            if (member.FieldType == typeof(bool))
            {
                member.SetValue(mask, true);
                continue;
            }

            // Nested masks: prefer the generated implicit bool conversion.
            var implicitOp = member.FieldType.GetMethod(
                "op_Implicit", BindingFlags.Public | BindingFlags.Static,
                types: [typeof(bool)]);

            if (implicitOp is not null)
            {
                member.SetValue(mask, implicitOp.Invoke(null, [true]));
                continue;
            }

            // Fall back to constructing the nested mask with everything on.
            member.SetValue(mask, System.Activator.CreateInstance(member.FieldType, args: [true, true]));
        }

        return mask;
    }

    private static string RenderField(RecordKind kind, IMajorRecord target, string field)
    {
        try
        {
            var property = kind.GetterInterface.GetInterfaces().Prepend(kind.GetterInterface)
                .Select(t => t.GetProperty(field, BindingFlags.Public | BindingFlags.Instance))
                .FirstOrDefault(p => p is not null);

            return property is null ? "<not inspectable>" : RecordDiffer.RenderValue(property.GetValue(target));
        }
        catch
        {
            return "<not inspectable>";
        }
    }
}
