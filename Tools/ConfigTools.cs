using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

[McpServerToolType]
public static class ConfigTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — saves agent tokens

    private sealed record DistributionRule(
        string Framework, string SourceMod, string File, int Line,
        string RuleType, IReadOnlyList<string> Segments, string Raw);

    [McpServerTool(Name = "get_distribution_rules")]
    [Description(
        "Reads SPID (*_DISTR.ini) and KID (*_KID.ini) distribution configs across all enabled mod folders — " +
        "the ini-driven half of how modpacks distribute spells, perks, items, outfits, and keywords at " +
        "runtime. These rules are INVISIBLE to plugin-record tools (they're not in any .esp), so check here " +
        "too when integrating a new item: a comparable item's tags may come from a KID rule that would also " +
        "match the new item (or could be made to). Each rule is returned with its raw line plus split " +
        "segments; segment[0] is what gets distributed, later segments are filters (SPID: " +
        "form|stringFilters|formFilters|levels|traits|count|chance; KID: keyword|targetType|filters|traits|chance). " +
        "Read-only.")]
    public static string GetDistributionRules(
        [Description("Substring to find anywhere in a rule line (case-insensitive), e.g. a keyword editor ID, item name, or 'ArmorHeavy'. Omit to list everything.")]
        string? query = null,
        [Description("Limit to one framework: 'spid' or 'kid'. Default: both.")]
        string? framework = null,
        [Description("Only scan this mod folder (name as shown in MO2's left pane).")]
        string? mod = null,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Skip this many rules (paging).")]
        int offset = 0,
        [Description("Maximum rules to return. 0 = no limit.")]
        int limit = 100) => ToolGuard.Run("get_distribution_rules", () =>
    {
        var includeSpid = framework is null || framework.Equals("spid", StringComparison.OrdinalIgnoreCase);
        var includeKid = framework is null || framework.Equals("kid", StringComparison.OrdinalIgnoreCase);
        if (!includeSpid && !includeKid)
        {
            throw new ToolInputException("invalid_input",
                $"Unknown framework '{framework}'. Use 'spid', 'kid', or omit for both.");
        }

        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));

        // Configs are loose files, so we scan folders directly (no plugin cache involved).
        var sources = new List<(string Dir, string Source)> { (paths.OverwriteDir, "overwrite") };
        foreach (var folder in Mo2Profile.GetEnabledModFolders(paths, profile))
        {
            sources.Add((Path.Combine(paths.ModsDir, folder), folder));
        }

        if (paths.GameDataDir is not null) sources.Add((paths.GameDataDir, "game data"));

        if (mod is not null)
        {
            sources = sources
                .Where(s => s.Source.Equals(mod, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (sources.Count == 0)
            {
                throw new ToolInputException("mod_not_found",
                    $"'{mod}' is not an enabled mod folder in this profile.");
            }
        }

        var rules = new List<DistributionRule>();
        var filesScanned = 0;

        foreach (var (dir, source) in sources)
        {
            if (!Directory.Exists(dir)) continue;

            foreach (var file in Directory.EnumerateFiles(dir, "*.ini", SearchOption.TopDirectoryOnly))
            {
                var fileName = Path.GetFileName(file);
                string fw;
                if (fileName.EndsWith("_DISTR.ini", StringComparison.OrdinalIgnoreCase) && includeSpid)
                {
                    fw = "SPID";
                }
                else if (fileName.EndsWith("_KID.ini", StringComparison.OrdinalIgnoreCase) && includeKid)
                {
                    fw = "KID";
                }
                else
                {
                    continue;
                }

                filesScanned++;
                var lineNumber = 0;

                foreach (var raw in File.ReadLines(file))
                {
                    lineNumber++;
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#') || line.StartsWith('['))
                    {
                        continue;
                    }

                    var eq = line.IndexOf('=');
                    if (eq <= 0) continue;

                    var ruleType = line[..eq].Trim();
                    var segments = line[(eq + 1)..].Split('|').Select(s => s.Trim()).ToArray();

                    rules.Add(new DistributionRule(fw, source, fileName, lineNumber, ruleType, segments, line));
                }
            }
        }

        var matched = string.IsNullOrEmpty(query)
            ? rules
            : rules.Where(r => r.Raw.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();

        var page = limit > 0
            ? matched.Skip(offset).Take(limit).ToList()
            : matched.Skip(offset).ToList();

        return JsonSerializer.Serialize(new
        {
            query,
            filesScanned,
            totalRules = rules.Count,
            matched = matched.Count,
            returned = page.Count,
            offset,
            rules = page.Select(r => new
            {
                framework = r.Framework,
                sourceMod = r.SourceMod,
                file = r.File,
                line = r.Line,
                ruleType = r.RuleType,
                segments = r.Segments,
                raw = r.Raw,
            }),
        }, Json);
    });
}
