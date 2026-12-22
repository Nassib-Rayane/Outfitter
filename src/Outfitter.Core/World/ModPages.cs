using System.Collections.Concurrent;
using Stt.Vfs;

namespace Outfitter.Core.World;

/// <summary>A mod, and where it was downloaded from when MO2 knows.</summary>
/// <param name="Through">The mod whose copy of the file the game reads, when that one was made from it by a tool.</param>
public sealed record ModSource(string Name, Uri? Page, string? Through = null);

/// <summary>Where each MO2 mod was downloaded from, as MO2 keeps it in the mod's meta.ini.</summary>
public sealed class ModPages(string modsFolder)
{
    private readonly ConcurrentDictionary<string, Uri?> _known = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The page of a mod, or null when MO2 does not know it.</summary>
    public Uri? Of(string? mod)
    {
        // The game's own files and MO2's overwrite are called "(...)": no mod folder is.
        if (string.IsNullOrWhiteSpace(mod) || mod[0] == '(') return null;
        return _known.GetOrAdd(mod, name =>
        {
            try
            {
                string file = Path.Combine(modsFolder, name, "meta.ini");
                return File.Exists(file) ? FromMeta(File.ReadLines(file)) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or UriFormatException) { return null; }
        });
    }

    internal static Uri? FromMeta(IEnumerable<string> lines)
    {
        var meta = QtIni.Parse(lines);
        // MO2 lets the user give a page of their own, which then counts more than the Nexus number.
        if (meta.GetBool("General", "hasCustomURL", false) && Uri.TryCreate(meta.Get("General", "url"), UriKind.Absolute, out var own)
            && (own.Scheme == Uri.UriSchemeHttps || own.Scheme == Uri.UriSchemeHttp)) return own;
        if (!int.TryParse(meta.Get("General", "modid"), out int id) || id <= 0) return null;
        string game = meta.Get("General", "gameName")?.ToLowerInvariant() switch
        {
            null or "" or "skyrimse" or "skyrimvr" => "skyrimspecialedition",
            "enderalse" => "enderalspecialedition",
            var other => Uri.EscapeDataString(other),
        };
        return new Uri($"https://www.nexusmods.com/{game}/mods/{id}");
    }
}
