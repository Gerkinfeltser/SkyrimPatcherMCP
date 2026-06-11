using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using Mutagen.Bethesda.Plugins;
using SkyrimModdingMcp.Engine;
using SkyrimModdingMcp.Mo2;

namespace SkyrimModdingMcp.Tools;

[McpServerToolType]
public static class PatchTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    [McpServerTool(Name = "create_patch")]
    [Description(
        "Creates a conflict-resolution patch plugin (.esp). For each requested record, the winning " +
        "override is forwarded into the patch, then selected fields are replaced with values from other " +
        "plugins in the chain ('damage from A, keywords from B') — use diff_record first to see fields and " +
        "sources. SAFETY: dry-run by default (nothing written until dryRun=false); output goes to a staging " +
        "folder, NEVER into mods/ — the live load order and existing plugins are never touched; existing " +
        "staged files are backed up before overwrite. Install the result manually in MO2 to use it.")]
    public static string CreatePatch(
        [Description("File name for the new patch, e.g. 'MyConflictPatch.esp'. Must not collide with any plugin in the load order.")]
        string patchName,
        [Description("Records to include, each with optional per-field source selections.")]
        PatchRecordSpec[] records,
        [Description("If true (DEFAULT), nothing is written — returns a preview of exactly what the patch would contain.")]
        bool dryRun = true,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Output folder. Defaults to '<mo2Root>\\SkyrimModdingMcp\\output'.")]
        string? outputDir = null,
        [Description("Allow overwriting an existing staged file with the same name (a timestamped backup is made first).")]
        bool overwriteExisting = false,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false)
    {
        if (!patchName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ||
            patchName.Contains('\\') || patchName.Contains('/'))
        {
            throw new ArgumentException("patchName must be a bare file name ending in .esp, e.g. 'MyConflictPatch.esp'.");
        }

        if (records.Length == 0)
        {
            throw new ArgumentException("No records given — nothing to patch.");
        }

        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);

        if (loadOrder.Plugins.Any(p => p.Entry.FileName.Equals(patchName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException(
                $"'{patchName}' already exists in the active load order. Pick a unique name — " +
                "this tool never modifies existing plugins.");
        }

        var patchKey = ModKey.FromNameAndExtension(patchName);
        var (mod, plan) = PatchBuilder.Build(loadOrder, records, patchKey);

        var stagingDir = outputDir ?? Path.Combine(paths.Root, "SkyrimModdingMcp", "output");
        var outputPath = Path.Combine(stagingDir, patchName);

        string? backupPath = null;
        var written = false;

        if (!dryRun)
        {
            Directory.CreateDirectory(stagingDir);

            if (File.Exists(outputPath))
            {
                if (!overwriteExisting)
                {
                    throw new InvalidOperationException(
                        $"'{outputPath}' already exists. Pass overwriteExisting=true to replace it " +
                        "(a timestamped backup will be made first).");
                }

                backupPath = $"{outputPath}.bak-{DateTime.Now:yyyyMMdd-HHmmss}";
                File.Copy(outputPath, backupPath);
            }

            // Master ordering must match the live load order or the game misreads FormIDs.
            var activeKeys = loadOrder.Plugins
                .Select(p => ModKey.FromNameAndExtension(p.Entry.FileName))
                .ToArray();

            // No single data folder exists in an MO2 setup (plugins live across mod folders),
            // and Skyrim doesn't need master headers resolved at write time.
            mod.BeginWrite
                .ToPath(outputPath)
                .WithLoadOrder(activeKeys)
                .WithNoDataFolder()
                .Write();

            written = true;
        }

        return JsonSerializer.Serialize(new
        {
            dryRun,
            written,
            outputPath,
            backupPath,
            patchName,
            profile = loadOrder.ProfileName,
            recordCount = plan.Count,
            records = plan.Select(r => new
            {
                recordType = r.RecordType,
                formKey = r.FormKey,
                editorId = r.EditorId,
                basedOnWinner = r.BasedOnWinner,
                appliedFields = r.AppliedFields.Select(f => new
                {
                    field = f.Field,
                    sourcePlugin = f.SourcePlugin,
                    resultingValue = f.ResultingValue,
                }),
            }),
            nextSteps = written
                ? "Install the staged .esp as a new mod in MO2 (place it last in the load order) and verify in xEdit before playing."
                : "Preview only — re-run with dryRun=false to write the file.",
        }, Json);
    }
}
