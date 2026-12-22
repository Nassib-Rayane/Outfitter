using System.IO.Enumeration;

namespace Stt.Vfs;

public enum SourceKind
{
    GameData,
    Mod,
    Overwrite,
}

/// <summary>A folder that contributes loose files: the game's Data folder, an MO2 mod, or the overwrite folder.</summary>
public sealed record FileSource(int Index, string Name, string Directory, SourceKind Kind);

public readonly record struct LooseEntry(int Source, long Size, long LastWriteTicks);

/// <summary>A file as the game sees it: the winning loose copy, or the winning archive entry.</summary>
public sealed record VfsFile(string Path, string Mod, string? FullPath, LoadedArchive? Archive, long Size, long LastWriteTicks)
{
    public bool IsLoose => Archive is null;

    /// <summary>"Mod" for loose files, "Mod (Archive.bsa)" for archived ones.</summary>
    public string Origin => Archive is null ? Mod : $"{Mod} ({Archive.Name})";
}

/// <summary>
/// MO2's virtual Data folder rebuilt from disk: which copy of every file wins in game and which
/// mod it comes from.
/// </summary>
/// <remarks>
/// Loose files are layered from lowest to highest priority: the game's Data folder, the enabled
/// mods from the bottom of modlist.txt to the top, then overwrite. Archives are layered separately
/// by <see cref="ArchiveSet"/>; any loose file beats any archived one.
/// </remarks>
public sealed class VirtualFileSystem
{
    public const string GameDataName = "(Game Data)";
    public const string OverwriteName = "(Overwrite)";

    // RootBuilder keeps files meant for the game's root folder in a "Root" folder inside the mod.
    private const string RootBuilderFolder = "Root";

    private readonly Dictionary<string, LooseEntry> _loose;
    private readonly Dictionary<string, List<int>> _overridden;
    private readonly Dictionary<string, LooseEntry> _rootFiles;
    private readonly Dictionary<int, List<string>> _pluginsBySource;
    private readonly Dictionary<string, int> _sourceByName;

    public IReadOnlyList<FileSource> Sources { get; }

    public ArchiveSet Archives { get; private set; } = ArchiveSet.Empty;

    public int LooseCount => _loose.Count;

    public string GamePath { get; }

    private VirtualFileSystem(
        IReadOnlyList<FileSource> sources,
        Dictionary<string, LooseEntry> loose,
        Dictionary<string, List<int>> overridden,
        Dictionary<string, LooseEntry> rootFiles,
        Dictionary<int, List<string>> pluginsBySource,
        string gamePath)
    {
        Sources = sources;
        _loose = loose;
        _overridden = overridden;
        _rootFiles = rootFiles;
        _pluginsBySource = pluginsBySource;
        GamePath = gamePath;
        _sourceByName = sources.ToDictionary(s => s.Name, s => s.Index, StringComparer.OrdinalIgnoreCase);
    }

    public static VirtualFileSystem Build(Mo2Profile profile, IProgress<string>? log = null)
    {
        var instance = profile.Instance;
        var sources = new List<FileSource> { new(0, GameDataName, instance.GameDataPath, SourceKind.GameData) };
        foreach (var mod in profile.EnabledModsByPriority.Reverse())
        {
            string dir = Path.Combine(instance.ModsPath, mod);
            if (Directory.Exists(dir)) sources.Add(new(sources.Count, mod, dir, SourceKind.Mod));
        }
        if (Directory.Exists(instance.OverwritePath))
            sources.Add(new(sources.Count, OverwriteName, instance.OverwritePath, SourceKind.Overwrite));

        log?.Report($"Indexing loose files of {sources.Count - 1} enabled mods...");

        var perSource = new List<RawEntry>[sources.Count];
        var skipSuffixes = instance.SkipFileSuffixes.ToArray();
        var skipDirs = new HashSet<string>(instance.SkipDirectories, StringComparer.OrdinalIgnoreCase);
        Parallel.For(0, sources.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 },
            i => perSource[i] = Enumerate(sources[i], skipSuffixes, skipDirs));

        var loose = new Dictionary<string, LooseEntry>(StringComparer.OrdinalIgnoreCase);
        var overridden = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var rootFiles = new Dictionary<string, LooseEntry>(StringComparer.OrdinalIgnoreCase);
        var plugins = new Dictionary<int, List<string>>();

        // Later sources have higher priority, so plain assignment leaves the winner in place.
        for (int i = 0; i < sources.Count; i++)
        {
            foreach (var e in perSource[i])
            {
                var entry = new LooseEntry(i, e.Size, e.LastWriteTicks);
                if (e.IsRootBuilder)
                {
                    rootFiles[e.RelativePath] = entry;
                    continue;
                }

                if (loose.TryGetValue(e.RelativePath, out var previous))
                {
                    if (!overridden.TryGetValue(e.RelativePath, out var losers)) overridden[e.RelativePath] = losers = [];
                    losers.Add(previous.Source);
                }
                loose[e.RelativePath] = entry;

                if (e.RelativePath.IndexOf('\\') < 0 && IsPluginFile(e.RelativePath))
                {
                    if (!plugins.TryGetValue(i, out var list)) plugins[i] = list = [];
                    list.Add(e.RelativePath);
                }
            }
        }

        log?.Report($"Indexed {loose.Count:N0} loose files ({overridden.Count:N0} overridden by higher-priority mods).");
        return new VirtualFileSystem(sources, loose, overridden, rootFiles, plugins, instance.GamePath);
    }

    internal void AttachArchives(ArchiveSet archives) => Archives = archives;

    public bool TryGetLoose(string path, out VfsFile file)
    {
        string key = DataPath.Normalize(path);
        if (_loose.TryGetValue(key, out var e))
        {
            var source = Sources[e.Source];
            file = new VfsFile(key, source.Name, Path.Combine(source.Directory, key), null, e.Size, e.LastWriteTicks);
            return true;
        }
        file = null!;
        return false;
    }

    /// <summary>The copy of a file the game loads, or null when no loose file or loaded archive has it.</summary>
    public VfsFile? Resolve(string path)
    {
        if (TryGetLoose(path, out var loose)) return loose;
        return Archives.Resolve(DataPath.Normalize(path));
    }

    public bool Exists(string path)
    {
        string key = DataPath.Normalize(path);
        return _loose.ContainsKey(key) || Archives.Contains(key);
    }

    public byte[] ReadAllBytes(VfsFile file) =>
        file.Archive is { } archive
            ? archive.Read(file.Path) ?? throw new FileNotFoundException($"'{file.Path}' vanished from {archive.Name}.")
            : File.ReadAllBytes(file.FullPath!);

    /// <summary>Winning loose files whose path matches <paramref name="filter"/>.</summary>
    public IEnumerable<VfsFile> EnumerateLoose(Func<string, bool> filter)
    {
        foreach (var (path, e) in _loose)
        {
            if (!filter(path)) continue;
            var source = Sources[e.Source];
            yield return new VfsFile(path, source.Name, Path.Combine(source.Directory, path), null, e.Size, e.LastWriteTicks);
        }
    }

    /// <summary>Mods whose copy of the file is hidden by the winning one, lowest priority first.</summary>
    public IReadOnlyList<string> OverriddenBy(string path) =>
        _overridden.TryGetValue(DataPath.Normalize(path), out var losers)
            ? losers.Select(i => Sources[i].Name).ToList()
            : [];

    /// <summary>Plugin files (esp/esm/esl) at the root of a mod, as the files are spelled on disk.</summary>
    public IReadOnlyList<string> PluginsInMod(string modName) =>
        _sourceByName.TryGetValue(modName, out int index) && _pluginsBySource.TryGetValue(index, out var list) ? list : [];

    /// <summary>
    /// A file of the game's root folder (SKSE runtime, ENB...). RootBuilder mods win over the
    /// real folder, because RootBuilder deploys them there when the game starts.
    /// </summary>
    public string? ResolveRootFile(string relativePath)
    {
        if (_rootFiles.TryGetValue(relativePath, out var e))
            return Path.Combine(Sources[e.Source].Directory, RootBuilderFolder, relativePath);

        string real = Path.Combine(GamePath, relativePath);
        return File.Exists(real) ? real : null;
    }

    private static bool IsPluginFile(string name) =>
        DataPath.HasExtension(name, ".esp") || DataPath.HasExtension(name, ".esm") || DataPath.HasExtension(name, ".esl");

    private readonly record struct RawEntry(string RelativePath, long Size, long LastWriteTicks, bool IsRootBuilder);

    private static List<RawEntry> Enumerate(FileSource source, string[] skipSuffixes, HashSet<string> skipDirs)
    {
        var result = new List<RawEntry>();
        if (!Directory.Exists(source.Directory)) return result;

        string root = source.Directory.TrimEnd('\\', '/');
        int rootLength = root.Length + 1;
        bool isModLike = source.Kind != SourceKind.GameData;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = 0,
            ReturnSpecialDirectories = false,
        };

        var files = new FileSystemEnumerable<RawEntry>(root,
            (ref FileSystemEntry e) =>
            {
                string relative = e.ToFullPath()[rootLength..];
                bool rootBuilder = isModLike
                    && relative.Length > RootBuilderFolder.Length + 1
                    && relative.StartsWith(RootBuilderFolder + @"\", StringComparison.OrdinalIgnoreCase);
                if (rootBuilder) relative = relative[(RootBuilderFolder.Length + 1)..];
                return new RawEntry(relative, e.Length, e.LastWriteTimeUtc.UtcTicks, rootBuilder);
            },
            options)
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) =>
            {
                if (e.IsDirectory) return false;
                foreach (var suffix in skipSuffixes)
                    if (e.FileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
                // MO2 keeps its own metadata next to the mod files; the game never sees it.
                return !(isModLike && e.Directory.Length == root.Length && e.FileName.Equals("meta.ini", StringComparison.OrdinalIgnoreCase));
            },
            ShouldRecursePredicate = (ref FileSystemEntry e) =>
            {
                if (skipDirs.Contains(e.FileName.ToString())) return false;
                foreach (var suffix in skipSuffixes)
                    if (e.FileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            },
        };

        foreach (var entry in files) result.Add(entry);
        return result;
    }
}
