using System.ComponentModel;
using System.Reflection;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Aspects;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;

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

public sealed record AdaptedRecordPlan(
    string RecordType,
    string TargetFormKey,
    string? TargetEditorId,
    string SourceFormKey,
    string? SourceEditorId,
    string SourcePlugin,
    IReadOnlyList<AppliedField> CopiedFields,
    IReadOnlyList<string> AddedKeywords);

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
    /// Builds an "adaptation" patch: overrides each target record and pulls selected
    /// fields and/or keywords from a DIFFERENT reference record of the same type.
    /// This is how a brand-new item gets integrated into a keyword-driven modpack:
    /// the reference's winning override already carries the final distributed tags
    /// (Synthesis/KID outputs are just plugins late in the load order), and we copy
    /// that integrated state onto the new record.
    ///
    /// Keywords are MERGED additively (target keeps its own, gains the reference's)
    /// rather than replaced — pass Keywords as a regular field instead to replace.
    /// </summary>
    public static (SkyrimMod Mod, List<AdaptedRecordPlan> Plan) BuildAdaptation(
        LoadedLoadOrder loadOrder,
        RecordKind kind,
        string sourceRecord,
        IReadOnlyList<string> targetRecords,
        IReadOnlyList<string>? fields,
        bool mergeKeywords,
        ModKey patchKey)
    {
        var mod = new SkyrimMod(patchKey, SkyrimRelease.SkyrimSE);
        mod.ModHeader.Author = "SkyrimModdingMcp";

        // The reference's WINNING override = its final integrated state.
        var sourceChain = RecordResolver.FindChain(loadOrder, kind, sourceRecord);
        var source = sourceChain[^1];

        var plan = new List<AdaptedRecordPlan>();

        foreach (var targetId in targetRecords)
        {
            var targetChain = RecordResolver.FindChain(loadOrder, kind, targetId);
            var winner = targetChain[^1];

            if (winner.Record.FormKey == source.Record.FormKey)
            {
                throw new ArgumentException(
                    $"Target '{targetId}' resolves to the same record as the source — nothing to adapt.");
            }

            var target = kind.GetOrAddAsOverride(mod, winner.Record);

            var copied = new List<AppliedField>();
            if (fields is { Count: > 0 })
            {
                var mask = BuildTranslationMask(kind, fields);
                kind.DeepCopyIn(target, source.Record, mask);

                foreach (var field in fields)
                {
                    copied.Add(new AppliedField(field, source.Plugin, RenderField(kind, target, field)));
                }
            }

            var addedKeywords = mergeKeywords
                ? MergeKeywords(target, source.Record)
                : new List<string>();

            plan.Add(new AdaptedRecordPlan(
                kind.Name,
                target.FormKey.ToString(),
                target.EditorID,
                source.Record.FormKey.ToString(),
                source.Record.EditorID,
                source.Plugin,
                copied,
                addedKeywords));
        }

        return (mod, plan);
    }

    /// <summary>Adds the source's keywords to the target without removing any. Returns the added FormKeys.</summary>
    private static List<string> MergeKeywords(IMajorRecord target, IMajorRecordGetter source)
    {
        if (target is not IKeyworded<IKeywordGetter> keywordedTarget ||
            source is not IKeywordedGetter<IKeywordGetter> keywordedSource)
        {
            throw new ArgumentException(
                $"{target.GetType().Name} records do not carry keywords — set mergeKeywords=false.");
        }

        var existing = new HashSet<FormKey>(
            keywordedTarget.Keywords?.Select(k => k.FormKey) ?? Enumerable.Empty<FormKey>());

        var added = new List<string>();
        foreach (var keyword in keywordedSource.Keywords ?? Enumerable.Empty<IFormLinkGetter<IKeywordGetter>>())
        {
            if (!existing.Add(keyword.FormKey)) continue;

            keywordedTarget.Keywords ??= new ExtendedList<IFormLinkGetter<IKeywordGetter>>();
            keywordedTarget.Keywords.Add(new FormLink<IKeywordGetter>(keyword.FormKey));
            added.Add(keyword.FormKey.ToString());
        }

        return added;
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
