using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Cache;
using Mutagen.Bethesda.Plugins.Order;
using Mutagen.Bethesda.Skyrim;

namespace Stt.Vfs;

/// <summary>
/// Mutagen's view of the load order, built from the physical plugin files MO2 would expose.
/// </summary>
/// <remarks>
/// Mutagen's usual environment reads plugins from the game's Data folder, which only contains
/// the mods while MO2's virtual file system is running. Opening each winning file from its mod
/// folder gives the same records without having to launch the tool through MO2.
/// </remarks>
public sealed class PluginEnvironment : IDisposable
{
    public required ILoadOrderGetter<IModListingGetter<ISkyrimModGetter>> LoadOrder { get; init; }
    public required ILinkCache<ISkyrimMod, ISkyrimModGetter> LinkCache { get; init; }

    /// <summary>Plugins Mutagen could not open, with the reason.</summary>
    public required IReadOnlyList<(ActivePlugin Plugin, string Error)> Failures { get; init; }

    public static PluginEnvironment Open(GameLoadOrder gameLoadOrder, IProgress<string>? log = null)
    {
        log?.Report($"Opening {gameLoadOrder.Plugins.Count} plugins with Mutagen...");

        var listings = new IModListingGetter<ISkyrimModGetter>[gameLoadOrder.Plugins.Count];
        var failures = new List<(ActivePlugin, string)>();
        var failureLock = new object();

        Parallel.For(0, gameLoadOrder.Plugins.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            var plugin = gameLoadOrder.Plugins[i];
            var modKey = ModKey.FromFileName(plugin.Name);
            try
            {
                var mod = SkyrimMod.CreateFromBinaryOverlay(new ModPath(modKey, plugin.FullPath), SkyrimRelease.SkyrimSE);
                listings[i] = new ModListing<ISkyrimModGetter>(mod, enabled: true);
            }
            catch (Exception ex)
            {
                lock (failureLock) failures.Add((plugin, ex.Message));
                listings[i] = ModListing<ISkyrimModGetter>.CreateUnloaded(modKey, enabled: true);
            }
        });

        var loadOrder = new LoadOrder<IModListingGetter<ISkyrimModGetter>>(listings);
        return new PluginEnvironment
        {
            LoadOrder = loadOrder,
            LinkCache = loadOrder.ToImmutableLinkCache<ISkyrimMod, ISkyrimModGetter>(),
            Failures = failures,
        };
    }

    public void Dispose() => LoadOrder.Dispose();
}
