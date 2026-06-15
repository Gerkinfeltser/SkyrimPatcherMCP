using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using SkyrimPatcherMcp.Engine;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

[McpServerToolType]
public static class HealthTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — saves agent tokens

    // Skyrim plugin header flag bits (checked raw to be robust against Mutagen enum renames).
    private const int MasterFlag = 0x1;
    private const int LightFlag = 0x200;

    [McpServerTool(Name = "audit_load_order")]
    [Description(
        "Health scan of the active load order. Reports: masters that are missing or disabled, masters " +
        "that load AFTER a plugin that depends on them (CTD risk), plugin files that are missing or failed " +
        "to parse, ESL-flag candidates (plugins that could be light-flagged to free a full plugin slot — " +
        "header-based heuristic, verify in xEdit before flagging), and full/light plugin slot usage vs the " +
        "engine's 254 full-slot limit. Run it before and after modlist changes. Read-only.")]
    public static string AuditLoadOrder(
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Maximum entries listed per issue category (counts are always complete). Default 50.")]
        int maxPerCategory = 50,
        [Description("Re-read the load order from disk (use after changing anything in MO2).")]
        bool reload = false) => ToolGuard.Run("audit_load_order", () =>
    {
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var loadOrder = LoadOrderCache.Get(paths, profile, reload);
        var prof = Mo2Profile.Load(paths, profile);

        // Enabled plugins in game load order, with their position.
        var enabledIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var disabledSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var entry in prof.Plugins)
        {
            if (entry.Enabled) enabledIndex[entry.FileName] = position++;
            else disabledSet.Add(entry.FileName);
        }

        var missingMasters = new List<object>();
        var outOfOrderMasters = new List<object>();
        var eslCandidates = new List<object>();
        var fullSlots = 0;
        var lightSlots = 0;

        foreach (var loaded in loadOrder.Plugins)
        {
            var name = loaded.Entry.FileName;
            var header = loaded.Mod.ModHeader;
            var flags = (int)header.Flags;
            var isEsl = name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);
            var isLight = isEsl || (flags & LightFlag) != 0;

            if (isLight) lightSlots++;
            else fullSlots++;

            if (!enabledIndex.TryGetValue(name, out var ownIndex)) continue;

            foreach (var masterRef in header.MasterReferences)
            {
                var master = masterRef.Master.FileName.ToString();

                if (!enabledIndex.TryGetValue(master, out var masterIndex))
                {
                    missingMasters.Add(new
                    {
                        plugin = name,
                        master,
                        status = disabledSet.Contains(master) ? "disabled" : "missing",
                    });
                }
                else if (masterIndex > ownIndex)
                {
                    outOfOrderMasters.Add(new
                    {
                        plugin = name,
                        pluginPosition = ownIndex,
                        master,
                        masterPosition = masterIndex,
                    });
                }
            }

            // ESL candidate heuristic: not already light, and the header's NextFormID implies
            // every new record sits in the light-eligible 0x800–0xFFF range. Cheap (header-only)
            // but not proof — xEdit's "can be ESL-flagged" check is authoritative.
            if (!isLight && header.Stats.NextFormID <= 0x1000)
            {
                eslCandidates.Add(new
                {
                    plugin = name,
                    nextFormId = $"0x{header.Stats.NextFormID:X}",
                    approxNewRecords = Math.Max(0, (long)header.Stats.NextFormID - 0x800),
                });
            }
        }

        var missingFiles = prof.Plugins
            .Where(p => p.Enabled && !p.FileExists)
            .Select(p => p.FileName)
            .ToList();

        return JsonSerializer.Serialize(new
        {
            profile = loadOrder.ProfileName,
            pluginsScanned = loadOrder.Plugins.Count,
            slotUsage = new
            {
                fullSlots,
                fullSlotLimit = 254,
                fullSlotsRemaining = 254 - fullSlots,
                lightSlots,
            },
            issues = new
            {
                missingOrDisabledMasters = new
                {
                    count = missingMasters.Count,
                    entries = missingMasters.Take(maxPerCategory),
                },
                mastersLoadingAfterDependent = new
                {
                    count = outOfOrderMasters.Count,
                    entries = outOfOrderMasters.Take(maxPerCategory),
                },
                missingPluginFiles = new
                {
                    count = missingFiles.Count,
                    entries = missingFiles.Take(maxPerCategory),
                },
                failedToParse = new
                {
                    count = loadOrder.LoadErrors.Count,
                    entries = loadOrder.LoadErrors.Take(maxPerCategory),
                },
            },
            eslFlagCandidates = new
            {
                count = eslCandidates.Count,
                note = "Header-based heuristic — verify with xEdit's 'can be ESL-flagged' before flagging.",
                entries = eslCandidates.Take(maxPerCategory),
            },
        }, Json);
    });
}
