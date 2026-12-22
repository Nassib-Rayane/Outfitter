using Outfitter.Core.Editing;
using Outfitter.Core.Layers;
using Outfitter.Core.Spid;
using Outfitter.Core.World;
using Stt.Core;
using Stt.Vfs;

namespace Outfitter.Core;

/// <summary>The MO2 setup Outfitter works on, read from disk without starting MO2 or the game.</summary>
public sealed class Setup
{
    public required Mo2Instance Instance { get; init; }
    public required Mo2Profile Profile { get; init; }
    public required VirtualFileSystem Vfs { get; init; }
    public required GameLoadOrder LoadOrder { get; init; }
    public required GameWorld World { get; init; }
    public required LayeredWorld Layers { get; init; }
    public required PlacedNpcs Placed { get; init; }

    /// <summary>The SPID files, in the order SPID reads them.</summary>
    public required IReadOnlyList<SpidFile> SpidFiles { get; init; }

    /// <summary>The Nexus page of each mod.</summary>
    public ModPages Pages => field ??= new(Instance.ModsPath);

    /// <summary>
    /// The mod a file comes from. When the one that wins has no page of its own (the output of
    /// ESLifier or of another tool), the mod whose file it replaces is the one to look at.
    /// </summary>
    public ModSource? SourceOf(string? mod, string? file)
    {
        if (string.IsNullOrEmpty(mod)) return null;
        if (Pages.Of(mod) is { } page) return new(mod, page);
        if (file is not null && mod[0] != '(')
        {
            foreach (string other in Vfs.OverriddenBy(file).Reverse())
                if (Pages.Of(other) is { } origin) return new(other, origin, mod);
        }
        return new(mod, null);
    }

    /// <summary>The mod a form comes from.</summary>
    public ModSource? SourceOf(Mutagen.Bethesda.Plugins.FormKey form)
    {
        string plugin = form.ModKey.FileName;
        return SourceOf(World.ModOf(plugin), plugin);
    }

    /// <summary>The MO2 mod Outfitter writes to.</summary>
    public OutputMod Output => new(Instance.ModsPath, History);

    private string History => WorkFolder.HistoryOf(Instance.ModsPath);

    /// <summary>Why the output mod would not do its work in game as MO2 stands, or null when it does.</summary>
    public string? OutputProblem()
    {
        if (!Output.Exists) return null;
        var mods = Mo2Profile.ReadEnabledModsByPriority(Profile.FolderPath);  // highest priority first
        int own = mods.ToList().FindIndex(m => m.Equals(OutputMod.Name, StringComparison.OrdinalIgnoreCase));
        if (own < 0) return $"'{OutputMod.Name}' is not enabled in MO2";
        var above = Output.Applied.Edited.Select(e => SpidFiles.FirstOrDefault(f => f.Name.Equals(e.File, StringComparison.OrdinalIgnoreCase))?.Mod).OfType<string>().Distinct()
            .Where(m => mods.Take(own).Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        return above.Count == 0 ? null : $"'{OutputMod.Name}' must come after {string.Join(", ", above)} in MO2, or their files win over its own";
    }

    public string SkseLogFolder => KnownPaths.SkseLogFolder(Instance.GameEdition);

    /// <summary>Whether mods, plugins or this tool's changes are no longer what they were at some time.</summary>
    public bool ChangedSince(DateTime time) =>
        new[] { Path.Combine(Profile.FolderPath, "modlist.txt"), Path.Combine(Profile.FolderPath, "plugins.txt") }.Any(f => File.Exists(f) && File.GetLastWriteTime(f) > time)
        || (Directory.Exists(History) && Directory.GetLastWriteTime(History) > time);

    /// <summary>What to say about a game recorded with another setup than today's.</summary>
    public const string ChangedNote = "Your mods or your changes are no longer those of that game: some differences may come from that.";

    public static Setup Load(string mo2Folder, string? profileName, IProgress<string>? log = null)
    {
        var instance = Mo2Instance.Load(mo2Folder);
        var profile = instance.OpenProfile(profileName);
        var vfs = VirtualFileSystem.Build(profile, log);
        Warm(profile, vfs);
        var loadOrder = GameLoadOrder.Build(profile, vfs);

        IReadOnlyList<SpidFile> spid = [];
        IReadOnlyList<SkyLine> sky = [];
        PlacedNpcs placed = null!;
        GameWorld world = null!;
        log?.Report($"Reading {loadOrder.Plugins.Count:N0} plugins...");
        Parallel.Invoke(
            () => world = GameWorld.Load(loadOrder),
            () => placed = PlacedNpcs.Read(loadOrder),
            () => spid = ReadSpid(vfs),
            () => sky = SkyLine.ReadAll(vfs));
        log?.Report($"{world.Npcs.Count:N0} NPCs placed {placed.Total:N0} times, {world.Outfits.Count:N0} outfits, {spid.Count} SPID files.");

        var report = DynamicNpcsReport.Read(KnownPaths.SkseLogFolder(instance.GameEdition));
        return new Setup
        {
            Instance = instance, Profile = profile, Vfs = vfs, LoadOrder = loadOrder, World = world, Placed = placed,
            SpidFiles = spid, Layers = new LayeredWorld(world, report, sky),
        };
    }

    /// <summary>
    /// The first open of each plugin after a boot costs milliseconds (disk, antivirus), and the load
    /// order opens thousands one by one: opening them together first turns 13 s into 3.
    /// </summary>
    private static void Warm(Mo2Profile profile, VirtualFileSystem vfs) =>
        Parallel.ForEach(profile.ActivePluginNames, new ParallelOptions { MaxDegreeOfParallelism = 8 }, name =>
        {
            if (!vfs.TryGetLoose(name, out var file)) return;
            try
            {
                using var stream = File.Open(file.FullPath!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                stream.ReadByte();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }  // reported by the load order
        });

    /// <summary>
    /// SPID sorts file names byte by byte: capitals come before small letters, "_" between them.
    /// Outfitter's own mod is looked through: its files are rebuilt from the originals.
    /// </summary>
    public static IReadOnlyList<SpidFile> ReadSpid(VirtualFileSystem vfs)
    {
        var folders = vfs.Sources.ToDictionary(s => s.Name, s => s.Directory, StringComparer.OrdinalIgnoreCase);
        var files = new List<SpidFile>();
        foreach (var file in vfs.EnumerateLoose(p => p.IndexOf('\\') < 0 && p.EndsWith(SpidParser.FileSuffix, StringComparison.OrdinalIgnoreCase)))
        {
            List<string> copies = [.. vfs.OverriddenBy(file.Path), file.Mod];
            copies.RemoveAll(m => m.Equals(OutputMod.Name, StringComparison.OrdinalIgnoreCase));
            if (copies.Count == 0) continue;
            string path = RealPath(Path.Combine(folders[copies[^1]], file.Path));
            files.Add(SpidParser.ParseFile(Path.GetFileName(path), copies[^1], path, copies[..^1]));
        }
        return [.. files.OrderBy(f => f.Name, StringComparer.Ordinal)];
    }

    /// <summary>The path as spelled on disk; the virtual folder may know the file under another mod's spelling.</summary>
    private static string RealPath(string path) =>
        Directory.EnumerateFiles(Path.GetDirectoryName(path)!, Path.GetFileName(path)).FirstOrDefault() ?? path;
}
