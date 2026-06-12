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

    /// <summary>
    /// Disposes all cached overlays and clears the cache. Required before overwriting a
    /// plugin file that is part of the load order — overlays memory-map their files, and
    /// Windows refuses writes to mapped files. The next Get() rebuilds from disk.
    /// </summary>
    public static void Invalidate()
    {
        lock (Gate)
        {
            if (_disposables is not null)
            {
                foreach (var d in _disposables) d.Dispose();
            }

            _disposables = null;
            _cached = null;
            _cacheKey = null;
        }
    }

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

            var plugins = new List<LoadedPlugin>();
            var disposables = new List<IDisposable>();
            var errors = new List<string>();

            foreach (var entry in profile.Plugins.Where(p => p.Enabled))
            {
                if (entry.FilePath is null)
                {
                    errors.Add($"{entry.FileName}: no physical file found");
                    continue;
                }

                try
                {
                    var mod = SkyrimMod.CreateFromBinaryOverlay(
                        new ModPath(entry.FilePath), SkyrimRelease.SkyrimSE);
                    disposables.Add(mod);
                    plugins.Add(new LoadedPlugin { Entry = entry, Mod = mod });
                }
                catch (Exception ex)
                {
                    errors.Add($"{entry.FileName}: {ex.Message}");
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
