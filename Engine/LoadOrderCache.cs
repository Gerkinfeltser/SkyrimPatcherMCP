using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Skyrim;
using SkyrimPatcherMcp.Mo2;

namespace SkyrimPatcherMcp.Engine;

public sealed class LoadedPlugin
{
    public required PluginEntry Entry { get; init; }
    public required ISkyrimModGetter Mod { get; init; }
}

public sealed class LoadedLoadOrder
{
    public required string ProfileName { get; init; }

    /// <summary>Enabled plugins that opened successfully, in load order.</summary>
    public required IReadOnlyList<LoadedPlugin> Plugins { get; init; }

    /// <summary>Plugins that were skipped (missing file or parse failure), with reasons.</summary>
    public required IReadOnlyList<string> LoadErrors { get; init; }

    private ILinkCache<ISkyrimMod, ISkyrimModGetter>? _linkCache;

    /// <summary>
    /// Lazily built link cache over the loaded overlays — needed for context-based
    /// resolution (winning overrides of deep records like cell placements). The first
    /// query of a record type indexes that type across the whole load order (slow once,
    /// fast afterwards).
    /// </summary>
    public ILinkCache<ISkyrimMod, ISkyrimModGetter> LinkCache =>
        _linkCache ??= Plugins.Select(p => p.Mod)
            .ToImmutableLinkCache<ISkyrimMod, ISkyrimModGetter>();
}

/// <summary>
/// Opens every enabled plugin as a read-only Mutagen binary overlay and caches the
/// result for the lifetime of the server process. Overlays are lazy and memory-mapped,
/// so the expensive part is the first scan of a record group, not the open.
///
/// The cache is keyed on (MO2 root, profile). It does NOT watch for file changes —
/// if the load order is edited in MO2 while the server is running, pass reload=true.
/// </summary>
public static class LoadOrderCache
{
    private static readonly object Gate = new();
    private static string? _cacheKey;
    private static LoadedLoadOrder? _cached;
    private static List<IDisposable>? _disposables;

    public static LoadedLoadOrder Get(Mo2Paths paths, string? profileName, bool reload = false)
    {
        lock (Gate)
        {
            var profile = Mo2Profile.Load(paths, profileName);
            var key = $"{paths.Root}|{profile.Name}";

            if (!reload && _cached is not null &&
                string.Equals(_cacheKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return _cached;
            }

            if (_disposables is not null)
            {
                foreach (var d in _disposables) d.Dispose();
            }

            var enabled = profile.Plugins.Where(p => p.Enabled).ToList();

            if (enabled.Count >= 500)
            {
                // Visible on stderr (stdout is reserved for the MCP protocol) so a long
                // first scan reads as progress, not a hang.
                Console.Error.WriteLine(
                    $"[SkyrimPatcherMcp] Opening {enabled.Count} plugins for profile '{profile.Name}' " +
                    "(first scan of a large load order can take a moment)...");
            }

            // Overlays are independent, memory-mapped, and lazy, so opening them in parallel
            // is safe and cuts the first-call wall time on large modlists. Results are placed
            // by index to preserve load order.
            var opened = new (LoadedPlugin? Plugin, IDisposable? Disposable, string? Error)[enabled.Count];

            Parallel.For(0, enabled.Count, i =>
            {
                var entry = enabled[i];
                if (entry.FilePath is null)
                {
                    opened[i] = (null, null, $"{entry.FileName}: no physical file found");
                    return;
                }

                try
                {
                    var mod = SkyrimMod.CreateFromBinaryOverlay(
                        new ModPath(entry.FilePath), SkyrimRelease.SkyrimSE);
                    opened[i] = (new LoadedPlugin { Entry = entry, Mod = mod }, mod, null);
                }
                catch (Exception ex)
                {
                    opened[i] = (null, null, $"{entry.FileName}: {ex.Message}");
                }
            });

            var plugins = new List<LoadedPlugin>(enabled.Count);
            var disposables = new List<IDisposable>(enabled.Count);
            var errors = new List<string>();

            foreach (var (plugin, disposable, error) in opened)
            {
                if (plugin is not null && disposable is not null)
                {
                    plugins.Add(plugin);
                    disposables.Add(disposable);
                }
                else if (error is not null)
                {
                    errors.Add(error);
                }
            }

            _cached = new LoadedLoadOrder
            {
                ProfileName = profile.Name,
                Plugins = plugins,
                LoadErrors = errors,
            };
            _cacheKey = key;
            _disposables = disposables;

            return _cached;
        }
    }
}
