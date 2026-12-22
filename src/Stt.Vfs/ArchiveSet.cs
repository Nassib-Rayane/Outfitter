using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Mutagen.Bethesda.Plugins;

namespace Stt.Vfs;

/// <summary>A BSA the game loads, with lazy, thread-safe access to its contents.</summary>
public sealed class LoadedArchive
{
    private readonly object _lock = new();
    private IArchiveReader? _reader;
    private Dictionary<string, IArchiveFile>? _files;

    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public required string Mod { get; init; }

    /// <summary>Position in the archive load order; later archives win.</summary>
    public required int Order { get; init; }

    /// <summary>The plugin whose name loads it, or null for archives listed in Skyrim.ini.</summary>
    public string? Plugin { get; init; }

    public long Size { get; init; }
    public long LastWriteTicks { get; init; }

    /// <summary>Ships with the game (base game, DLC, Creation Club) rather than with an MO2 mod.</summary>
    public bool IsVanilla { get; init; }

    /// <summary>Every file in the archive with its normalised path.</summary>
    public IReadOnlyDictionary<string, IArchiveFile> Files
    {
        get
        {
            lock (_lock)
            {
                if (_files is not null) return _files;
                _reader ??= Archive.CreateReader(GameRelease.SkyrimSE, FullPath);
                var files = new Dictionary<string, IArchiveFile>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in _reader.Files) files[DataPath.Normalize(f.Path)] = f;
                return _files = files;
            }
        }
    }

    public byte[]? Read(string path)
    {
        var files = Files;
        if (!files.TryGetValue(DataPath.Normalize(path), out var file)) return null;
        // Mutagen's readers share one stream; serialise reads of the same archive.
        lock (_lock) return file.GetBytes();
    }

    public override string ToString() => Name;
}

/// <summary>
/// The archives the game loads, in load order, and which archive wins for every path inside them.
/// </summary>
/// <remarks>
/// Archives listed in Skyrim.ini (sResourceArchiveList, sResourceArchiveList2) load first, then
/// each plugin's own archives in plugin load order. Mutagen decides which archive names belong to
/// a plugin. When two loaded archives hold the same path, the later one wins.
/// </remarks>
public sealed class ArchiveSet
{
    private static readonly string[] DefaultIniArchives =
    [
        "Skyrim - Misc.bsa", "Skyrim - Shaders.bsa", "Skyrim - Interface.bsa", "Skyrim - Animations.bsa",
        "Skyrim - Meshes0.bsa", "Skyrim - Meshes1.bsa", "Skyrim - Sounds.bsa",
        "Skyrim - Voices_en0.bsa", "Skyrim - Textures0.bsa", "Skyrim - Textures1.bsa", "Skyrim - Textures2.bsa",
        "Skyrim - Textures3.bsa", "Skyrim - Textures4.bsa", "Skyrim - Textures5.bsa", "Skyrim - Textures6.bsa",
        "Skyrim - Textures7.bsa", "Skyrim - Textures8.bsa", "Skyrim - Patch.bsa",
    ];

    private readonly Dictionary<string, int> _winner;

    public static ArchiveSet Empty { get; } = new([], [], [], new(StringComparer.OrdinalIgnoreCase));

    public IReadOnlyList<LoadedArchive> Loaded { get; }

    /// <summary>Archives present in the Data folder that nothing loads.</summary>
    public IReadOnlyList<VfsFile> NotLoaded { get; }

    /// <summary>Loaded archives whose directory could not be read.</summary>
    public IReadOnlyList<(LoadedArchive Archive, string Error)> Unreadable { get; }

    private ArchiveSet(
        IReadOnlyList<LoadedArchive> loaded,
        IReadOnlyList<VfsFile> notLoaded,
        IReadOnlyList<(LoadedArchive, string)> unreadable,
        Dictionary<string, int> winner)
    {
        Loaded = loaded;
        NotLoaded = notLoaded;
        Unreadable = unreadable;
        _winner = winner;
    }

    public bool Contains(string normalizedPath) => _winner.ContainsKey(normalizedPath);

    public VfsFile? Resolve(string normalizedPath)
    {
        if (!_winner.TryGetValue(normalizedPath, out int index)) return null;
        var archive = Loaded[index];
        var file = archive.Files[normalizedPath];
        return new VfsFile(normalizedPath, archive.Mod, null, archive, file.Size, archive.LastWriteTicks);
    }

    /// <summary>Paths for which <paramref name="archive"/> is the winning archive.</summary>
    public IEnumerable<string> WinningPaths(LoadedArchive archive, Func<string, bool> filter)
    {
        foreach (var path in archive.Files.Keys)
        {
            if (filter(path) && _winner.TryGetValue(path, out int index) && index == archive.Order) yield return path;
        }
    }

    public static ArchiveSet Build(VirtualFileSystem vfs, GameLoadOrder loadOrder, GameIni ini, IProgress<string>? log = null)
    {
        var bsas = vfs.EnumerateLoose(p => p.IndexOf('\\') < 0 && DataPath.HasExtension(p, ".bsa"))
            .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var byName = bsas.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var ordered = new List<(VfsFile File, string? Plugin)>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in IniArchives(ini))
        {
            if (byName.TryGetValue(name, out var file) && taken.Add(name)) ordered.Add((file, null));
        }

        foreach (var plugin in loadOrder.Plugins)
        {
            if (!ModKey.TryFromFileName(plugin.Name, out var modKey)) continue;
            string baseName = Path.GetFileNameWithoutExtension(plugin.Name);
            var mine = bsas
                .Where(f => !taken.Contains(f.Path) && Archive.IsApplicable(GameRelease.SkyrimSE, modKey, f.Path))
                // "<plugin>.bsa" before "<plugin> - Textures.bsa" and friends.
                .OrderBy(f => Path.GetFileNameWithoutExtension(f.Path).Equals(baseName, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var file in mine)
            {
                taken.Add(file.Path);
                ordered.Add((file, plugin.Name));
            }
        }

        var loaded = ordered.Select((o, i) => new LoadedArchive
        {
            Name = o.File.Path,
            FullPath = o.File.FullPath!,
            Mod = o.File.Mod,
            Order = i,
            Plugin = o.Plugin,
            Size = o.File.Size,
            LastWriteTicks = o.File.LastWriteTicks,
            IsVanilla = o.File.Mod == VirtualFileSystem.GameDataName,
        }).ToList();

        log?.Report($"Reading the directories of {loaded.Count} loaded archives...");

        var errors = new string?[loaded.Count];
        Parallel.For(0, loaded.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            try { _ = loaded[i].Files; }
            catch (Exception ex) { errors[i] = ex.Message; }
        });

        var winner = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var unreadable = new List<(LoadedArchive, string)>();
        foreach (var archive in loaded)
        {
            if (errors[archive.Order] is { } error)
            {
                unreadable.Add((archive, error));
                continue;
            }
            foreach (var path in archive.Files.Keys) winner[path] = archive.Order;
        }

        var notLoaded = bsas.Where(f => !taken.Contains(f.Path)).ToList();
        var set = new ArchiveSet(loaded, notLoaded, unreadable, winner);
        vfs.AttachArchives(set);
        log?.Report($"Indexed {winner.Count:N0} archived files from {loaded.Count - unreadable.Count} archives.");
        return set;
    }

    private static IEnumerable<string> IniArchives(GameIni ini)
    {
        var listed = new[] { "sResourceArchiveList", "sResourceArchiveList2" }
            .Select(key => ini.Get("Archive", key))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .SelectMany(v => v!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToList();
        return listed.Count > 0 ? listed : DefaultIniArchives;
    }
}
