namespace Stt.Vfs;

/// <summary>A plugin the game will load, where it comes from and how it is flagged.</summary>
public sealed class ActivePlugin
{
    public required string Name { get; init; }
    public required int LoadOrderIndex { get; init; }

    /// <summary>The winning copy on disk.</summary>
    public required string FullPath { get; init; }

    /// <summary>The MO2 mod providing the winning copy.</summary>
    public required string Mod { get; init; }

    public bool IsImplicit { get; init; }
    public PluginHeader? Header { get; init; }
    public string? HeaderError { get; init; }

    public bool IsMaster =>
        Name.EndsWith(".esm", StringComparison.OrdinalIgnoreCase)
        || Name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase)
        || Header?.HasMasterFlag == true;

    public bool IsLight =>
        Name.EndsWith(".esl", StringComparison.OrdinalIgnoreCase) || Header?.HasLightFlag == true;

    /// <summary>Runtime slot as Crash Logger prints it: "0A" for full plugins, "FE:01C" for light ones.</summary>
    public string RuntimeSlot { get; internal set; } = "";

    public override string ToString() => Name;
}

/// <summary>
/// The load order the game will use: base masters, Creation Club content listed in Skyrim.ccc,
/// then the plugins plugins.txt marks active, with masters moved ahead of non-masters as the
/// engine does.
/// </summary>
public sealed class GameLoadOrder
{
    public static readonly IReadOnlyList<string> BaseMasters =
        ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"];

    private readonly Dictionary<string, ActivePlugin> _byName;

    public IReadOnlyList<ActivePlugin> Plugins { get; }

    /// <summary>Plugins plugins.txt marks active but no enabled mod provides.</summary>
    public IReadOnlyList<string> MissingActivePlugins { get; }

    public int FullCount => Plugins.Count(p => !p.IsLight);
    public int LightCount => Plugins.Count(p => p.IsLight);

    private GameLoadOrder(IReadOnlyList<ActivePlugin> plugins, IReadOnlyList<string> missing)
    {
        Plugins = plugins;
        MissingActivePlugins = missing;
        _byName = plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
    }

    public ActivePlugin? Find(string name) => _byName.GetValueOrDefault(name);

    /// <summary>Base masters, DLC and Creation Club plugins: content shipped by Bethesda.</summary>
    public bool IsBaseGame(string pluginName) => Find(pluginName)?.IsImplicit == true;

    public static GameLoadOrder Build(Mo2Profile profile, VirtualFileSystem vfs)
    {
        var implicitNames = new List<string>(BaseMasters);
        string ccc = Path.Combine(profile.Instance.GamePath, "Skyrim.ccc");
        if (File.Exists(ccc))
            implicitNames.AddRange(File.ReadAllLines(ccc).Select(l => l.Trim()).Where(l => l.Length > 0));

        var names = new List<(string Name, bool Implicit)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in implicitNames)
        {
            if (vfs.TryGetLoose(name, out _) && seen.Add(name)) names.Add((name, true));
        }

        var missing = new List<string>();
        foreach (var name in profile.ActivePluginNames)
        {
            if (!seen.Add(name)) continue;
            if (vfs.TryGetLoose(name, out _)) names.Add((name, false));
            else missing.Add(name);
        }

        var plugins = new List<ActivePlugin>(names.Count);
        foreach (var (name, isImplicit) in names)
        {
            vfs.TryGetLoose(name, out var file);
            PluginHeader? header = null;
            string? error = null;
            try { header = PluginHeader.Read(file.FullPath!); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { error = ex.Message; }

            plugins.Add(new ActivePlugin
            {
                // Spell the plugin as the file on disk; plugins.txt is often lower-cased.
                Name = Path.GetFileName(file.FullPath!),
                LoadOrderIndex = 0,
                FullPath = file.FullPath!,
                Mod = file.Mod,
                IsImplicit = isImplicit,
                Header = header,
                HeaderError = error,
            });
        }

        // The engine loads every master-flagged file before the others, whatever plugins.txt says.
        var ordered = plugins.Where(p => p.IsMaster).Concat(plugins.Where(p => !p.IsMaster))
            .Select((p, i) => new ActivePlugin
            {
                Name = p.Name,
                LoadOrderIndex = i,
                FullPath = p.FullPath,
                Mod = p.Mod,
                IsImplicit = p.IsImplicit,
                Header = p.Header,
                HeaderError = p.HeaderError,
            })
            .ToList();

        int full = 0, light = 0;
        foreach (var p in ordered)
            p.RuntimeSlot = p.IsLight ? $"FE:{light++:X3}" : $"{full++:X2}";

        return new GameLoadOrder(ordered, missing);
    }
}
