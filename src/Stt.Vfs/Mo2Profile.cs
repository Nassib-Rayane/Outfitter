using Stt.Core;

namespace Stt.Vfs;

/// <summary>
/// An MO2 profile: which mods are enabled and in what priority, which plugins are active, and
/// whether the game INIs are profile-specific.
/// </summary>
/// <remarks>
/// Adapted from NPCNViewer. Enumerating the mods folder alphabetically says nothing about which
/// mod wins: MO2 decides that with modlist.txt, whose FIRST line is the HIGHEST priority. The
/// same file also records which mods are disabled, and those must not be indexed at all.
/// </remarks>
public sealed class Mo2Profile
{
    // MO2 marks each line with its state. '+' is enabled, '-' disabled, and '*' marks an
    // unmanaged mod (DLC, Creation Club), which is also active.
    private const string SeparatorSuffix = "_separator";

    public required Mo2Instance Instance { get; init; }
    public required string Name { get; init; }
    public required string FolderPath { get; init; }

    /// <summary>Enabled mod names, highest priority first.</summary>
    public required IReadOnlyList<string> EnabledModsByPriority { get; init; }

    /// <summary>Plugins marked active in plugins.txt, in file order. Excludes the implicit base masters.</summary>
    public required IReadOnlyList<string> ActivePluginNames { get; init; }

    /// <summary>Game INIs live in the profile folder instead of My Games.</summary>
    public bool LocalSettings { get; init; }

    public bool LocalSaves { get; init; }

    public string IniFolder => LocalSettings ? FolderPath : KnownPaths.MyGamesFolder(Instance.GameEdition);

    public string SavesFolder => LocalSaves
        ? Path.Combine(FolderPath, "saves")
        : Path.Combine(KnownPaths.MyGamesFolder(Instance.GameEdition), "Saves");

    public static Mo2Profile Load(Mo2Instance instance, string folder)
    {
        if (!File.Exists(Path.Combine(folder, "modlist.txt")))
            throw new FileNotFoundException($"'{folder}' is not an MO2 profile (no modlist.txt).");

        var settings = File.Exists(Path.Combine(folder, "settings.ini"))
            ? QtIni.Load(Path.Combine(folder, "settings.ini"))
            : QtIni.Parse([]);

        return new Mo2Profile
        {
            Instance = instance,
            Name = Path.GetFileName(folder.TrimEnd('\\', '/')),
            FolderPath = folder,
            EnabledModsByPriority = ReadEnabledModsByPriority(folder),
            ActivePluginNames = ReadActivePlugins(folder),
            LocalSettings = settings.GetBool("General", "LocalSettings", false),
            LocalSaves = settings.GetBool("General", "LocalSaves", false),
        };
    }

    /// <summary>
    /// Enabled mod names for the profile, highest priority first.
    /// </summary>
    public static IReadOnlyList<string> ReadEnabledModsByPriority(string profileFolder)
    {
        var mods = new List<string>();
        foreach (var raw in File.ReadAllLines(Path.Combine(profileFolder, "modlist.txt")))
        {
            var line = raw.Trim();
            if (line.Length < 2 || line[0] == '#') continue;

            char marker = line[0];
            if (marker != '+' && marker != '*') continue;   // '-' is disabled

            string name = line[1..];
            if (name.EndsWith(SeparatorSuffix, StringComparison.OrdinalIgnoreCase)) continue;

            mods.Add(name);
        }
        return mods;
    }

    /// <summary>Plugins plugins.txt marks active ('*' prefix), in load-order sequence.</summary>
    public static IReadOnlyList<string> ReadActivePlugins(string profileFolder)
    {
        string path = Path.Combine(profileFolder, "plugins.txt");
        if (!File.Exists(path)) return [];

        var plugins = new List<string>();
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim();
            if (line.Length < 2 || line[0] != '*') continue;
            plugins.Add(line[1..].Trim());
        }
        return plugins;
    }
}
