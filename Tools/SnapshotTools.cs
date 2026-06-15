using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Tools;

public sealed class SnapshotEntry
{
    public required string FileName { get; set; }
    public required bool Enabled { get; set; }
    public string? Source { get; set; }
    public long FileSize { get; set; } = -1;
    public long FileMtimeUtcTicks { get; set; } = -1;
}

public sealed class LoadOrderSnapshot
{
    public required string Profile { get; set; }
    public required DateTime TakenAtUtc { get; set; }
    public required List<SnapshotEntry> Entries { get; set; }
}

[McpServerToolType]
public static class SnapshotTools
{
    private static readonly JsonSerializerOptions Json =
        new(JsonSerializerDefaults.Web); // compact output — saves agent tokens

    [McpServerTool(Name = "save_load_order_snapshot")]
    [Description(
        "Saves a snapshot of the current load order (every plugin's name, enabled state, source mod, file " +
        "size and timestamp) as a JSON file in the staging area. Take one before any modlist change or " +
        "Wabbajack update, then use compare_load_order_snapshots afterwards to see exactly what changed. " +
        "Writes only a metadata file — no plugins or MO2 files are touched.")]
    public static string SaveSnapshot(
        [Description("Snapshot name, e.g. 'before-update'. Defaults to a timestamp.")]
        string? name = null,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name. Defaults to the profile currently selected in MO2.")]
        string? profile = null) => ToolGuard.Run("save_load_order_snapshot", () =>
    {
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));
        var snapshot = CaptureCurrent(paths, profile);

        var safeName = Sanitize(name ?? DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        var dir = SnapshotsDir(paths);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, safeName + ".json");

        File.WriteAllText(path, JsonSerializer.Serialize(snapshot, Json));

        return JsonSerializer.Serialize(new
        {
            saved = true,
            name = safeName,
            path,
            profile = snapshot.Profile,
            pluginCount = snapshot.Entries.Count,
            enabledCount = snapshot.Entries.Count(e => e.Enabled),
        }, Json);
    });

    [McpServerTool(Name = "compare_load_order_snapshots")]
    [Description(
        "Compares a saved load-order snapshot against the CURRENT state (default) or against a second " +
        "snapshot. Reports plugins added, removed, enabled/disabled, supplied by a different mod folder, " +
        "with changed file contents (size/timestamp), and moved in load order. The answer to 'what changed " +
        "since the pack last worked?'. Read-only.")]
    public static string CompareSnapshots(
        [Description("Name of the baseline snapshot (as given to save_load_order_snapshot).")]
        string snapshot,
        [Description("Name of a second snapshot to compare against. Omit to compare against the current live state.")]
        string? against = null,
        [Description("MO2 root folder. Defaults to the MO2_ROOT environment variable, then auto-detection.")]
        string? mo2Root = null,
        [Description("MO2 profile name (for the live side). Defaults to the profile currently selected in MO2.")]
        string? profile = null,
        [Description("Maximum entries listed per change category (counts are always complete). Default 100.")]
        int maxPerCategory = 100) => ToolGuard.Run("compare_load_order_snapshots", () =>
    {
        var paths = Mo2Paths.Discover(LoadOrderTools.ResolveRoot(mo2Root));

        var baseline = LoadSnapshot(paths, snapshot);
        var current = against is null
            ? CaptureCurrent(paths, profile)
            : LoadSnapshot(paths, against);

        var baseByName = baseline.Entries.ToDictionary(e => e.FileName, StringComparer.OrdinalIgnoreCase);
        var currByName = current.Entries.ToDictionary(e => e.FileName, StringComparer.OrdinalIgnoreCase);

        var added = current.Entries.Where(e => !baseByName.ContainsKey(e.FileName))
            .Select(e => new { e.FileName, e.Source, e.Enabled }).ToList();
        var removed = baseline.Entries.Where(e => !currByName.ContainsKey(e.FileName))
            .Select(e => new { e.FileName, e.Source }).ToList();

        var enabledChanged = new List<object>();
        var sourceChanged = new List<object>();
        var contentChanged = new List<object>();

        foreach (var entry in baseline.Entries)
        {
            if (!currByName.TryGetValue(entry.FileName, out var now)) continue;

            if (entry.Enabled != now.Enabled)
            {
                enabledChanged.Add(new { entry.FileName, was = entry.Enabled, isNow = now.Enabled });
            }

            if (!string.Equals(entry.Source, now.Source, StringComparison.OrdinalIgnoreCase))
            {
                sourceChanged.Add(new { entry.FileName, was = entry.Source, isNow = now.Source });
            }
            else if (entry.FileSize >= 0 && now.FileSize >= 0 &&
                     (entry.FileSize != now.FileSize || entry.FileMtimeUtcTicks != now.FileMtimeUtcTicks))
            {
                contentChanged.Add(new { entry.FileName, sizeWas = entry.FileSize, sizeNow = now.FileSize });
            }
        }

        var moved = DetectMoves(baseline, current, maxPerCategory, out var movedCount);

        return JsonSerializer.Serialize(new
        {
            baseline = new { name = snapshot, baseline.Profile, baseline.TakenAtUtc },
            comparedTo = against ?? "current state",
            changes = new
            {
                added = new { count = added.Count, entries = added.Take(maxPerCategory) },
                removed = new { count = removed.Count, entries = removed.Take(maxPerCategory) },
                enabledChanged = new { count = enabledChanged.Count, entries = enabledChanged.Take(maxPerCategory) },
                sourceModChanged = new { count = sourceChanged.Count, entries = sourceChanged.Take(maxPerCategory) },
                fileContentChanged = new { count = contentChanged.Count, entries = contentChanged.Take(maxPerCategory) },
                movedInLoadOrder = new { count = movedCount, entries = moved },
            },
            unchanged = baseline.Entries.Count - enabledChanged.Count - sourceChanged.Count
                - contentChanged.Count - removed.Count,
        }, Json);
    });

    private static LoadOrderSnapshot CaptureCurrent(Mo2Paths paths, string? profile)
    {
        var prof = Mo2Profile.Load(paths, profile);

        var entries = prof.Plugins.Select(p =>
        {
            long size = -1, mtime = -1;
            if (p.FilePath is not null && File.Exists(p.FilePath))
            {
                var info = new FileInfo(p.FilePath);
                size = info.Length;
                mtime = info.LastWriteTimeUtc.Ticks;
            }

            return new SnapshotEntry
            {
                FileName = p.FileName,
                Enabled = p.Enabled,
                Source = p.Source,
                FileSize = size,
                FileMtimeUtcTicks = mtime,
            };
        }).ToList();

        return new LoadOrderSnapshot
        {
            Profile = prof.Name,
            TakenAtUtc = DateTime.UtcNow,
            Entries = entries,
        };
    }

    private static LoadOrderSnapshot LoadSnapshot(Mo2Paths paths, string name)
    {
        var path = Path.Combine(SnapshotsDir(paths), Sanitize(name) + ".json");
        if (!File.Exists(path))
        {
            var available = Directory.Exists(SnapshotsDir(paths))
                ? string.Join(", ", Directory.EnumerateFiles(SnapshotsDir(paths), "*.json")
                    .Select(f => Path.GetFileNameWithoutExtension(f)))
                : "(none)";
            throw new ToolInputException("snapshot_not_found",
                $"Snapshot '{name}' not found. Available snapshots: {available}");
        }

        return JsonSerializer.Deserialize<LoadOrderSnapshot>(File.ReadAllText(path), Json)
            ?? throw new InvalidOperationException($"Snapshot '{name}' could not be parsed.");
    }

    /// <summary>
    /// Order-move detection over plugins enabled in both sides: project the current order
    /// into baseline positions and find the longest increasing subsequence — anything
    /// outside it has genuinely moved (insertions/removals alone don't flag neighbors).
    /// </summary>
    private static List<object> DetectMoves(
        LoadOrderSnapshot baseline, LoadOrderSnapshot current, int max, out int movedCount)
    {
        var baseOrder = baseline.Entries.Where(e => e.Enabled).Select(e => e.FileName).ToList();
        var currOrder = current.Entries.Where(e => e.Enabled).Select(e => e.FileName).ToList();

        var basePos = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < baseOrder.Count; i++) basePos[baseOrder[i]] = i;

        var common = new List<(string Name, int BaseIndex, int CurrIndex)>();
        for (var i = 0; i < currOrder.Count; i++)
        {
            if (basePos.TryGetValue(currOrder[i], out var bi)) common.Add((currOrder[i], bi, i));
        }

        var keep = LisPositions(common.Select(c => c.BaseIndex).ToList());

        var moved = new List<object>();
        movedCount = 0;
        for (var i = 0; i < common.Count; i++)
        {
            if (keep.Contains(i)) continue;
            movedCount++;
            if (moved.Count < max)
            {
                moved.Add(new
                {
                    fileName = common[i].Name,
                    positionWas = common[i].BaseIndex,
                    positionNow = common[i].CurrIndex,
                });
            }
        }

        return moved;
    }

    /// <summary>Positions forming a longest increasing subsequence (patience algorithm, O(n log n)).</summary>
    private static HashSet<int> LisPositions(IReadOnlyList<int> sequence)
    {
        var tailPositions = new List<int>();
        var tailValues = new List<int>();
        var previous = new int[sequence.Count];
        Array.Fill(previous, -1);

        for (var i = 0; i < sequence.Count; i++)
        {
            var value = sequence[i];
            int lo = 0, hi = tailValues.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (tailValues[mid] < value) lo = mid + 1;
                else hi = mid;
            }

            if (lo > 0) previous[i] = tailPositions[lo - 1];

            if (lo == tailValues.Count)
            {
                tailPositions.Add(i);
                tailValues.Add(value);
            }
            else
            {
                tailPositions[lo] = i;
                tailValues[lo] = value;
            }
        }

        var result = new HashSet<int>();
        if (tailPositions.Count > 0)
        {
            var cursor = tailPositions[^1];
            while (cursor != -1)
            {
                result.Add(cursor);
                cursor = previous[cursor];
            }
        }

        return result;
    }

    private static string SnapshotsDir(Mo2Paths paths) =>
        Path.Combine(paths.Root, "SkyrimPatcherMcp", "snapshots");

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Where(c => !invalid.Contains(c)).ToArray()).Trim();
        if (cleaned.Length == 0) throw new ArgumentException($"'{name}' is not a usable snapshot name.");
        return cleaned;
    }
}
