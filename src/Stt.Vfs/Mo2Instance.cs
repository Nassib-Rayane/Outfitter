using System.Diagnostics;

namespace Stt.Vfs;

/// <summary>A program set up in MO2's list of executables.</summary>
public sealed record Mo2Executable(string Title, string Binary, string Arguments);

/// <summary>
/// An MO2 instance read straight from disk: where the game and the mods live, and which profile
/// is selected. Nothing here goes through MO2's virtual file system.
/// </summary>
public sealed class Mo2Instance
{
    public const string IniFileName = "ModOrganizer.ini";

    public required string RootPath { get; init; }
    public required string GamePath { get; init; }
    public string? GameEdition { get; init; }
    public required string SelectedProfile { get; init; }
    public required string ModsPath { get; init; }
    public required string ProfilesPath { get; init; }
    public required string OverwritePath { get; init; }

    /// <summary>File suffixes MO2 hides from the game (by default <c>.mohidden</c>).</summary>
    public IReadOnlyList<string> SkipFileSuffixes { get; init; } = [".mohidden"];

    /// <summary>Directory names MO2 hides from the game (by default <c>.git</c>).</summary>
    public IReadOnlyList<string> SkipDirectories { get; init; } = [".git"];

    /// <summary>ESLifier's install folder, from the settings of its MO2 plugin, when configured.</summary>
    public string? EslifierFolder { get; init; }

    public IReadOnlyList<Mo2Executable> Executables { get; init; } = [];

    public string GameDataPath => Path.Combine(GamePath, "Data");

    public string GameExecutablePath => Path.Combine(GamePath, "SkyrimSE.exe");

    public string ModOrganizerExecutable => Path.Combine(RootPath, "ModOrganizer.exe");

    /// <summary>
    /// Loads an instance from its folder (the one holding <c>ModOrganizer.ini</c>) or from the INI
    /// itself. Portable instances keep the INI next to <c>ModOrganizer.exe</c>; global ones under
    /// <c>%LOCALAPPDATA%\ModOrganizer\&lt;name&gt;</c>.
    /// </summary>
    public static Mo2Instance Load(string folderOrIni)
    {
        string iniPath = File.Exists(folderOrIni) ? folderOrIni : Path.Combine(folderOrIni, IniFileName);
        if (!File.Exists(iniPath))
            throw new FileNotFoundException(folderOrIni.Length == 0 ? "Which MO2 folder? Give it with --mo2: it is the one with ModOrganizer.ini in it." : $"No {IniFileName} found at '{folderOrIni}'. Point --mo2 at your MO2 instance folder.", iniPath);

        var ini = QtIni.Load(iniPath);
        string root = Path.GetDirectoryName(Path.GetFullPath(iniPath))!;

        string gamePath = ini.Get("General", "gamePath")
                          ?? throw new InvalidDataException($"{iniPath} does not define gamePath.");
        string profile = ini.Get("General", "selected_profile") ?? "Default";

        // Custom directory settings use %BASE_DIR% as a placeholder for base_directory.
        string baseDir = ExpandDir(ini.Get("Settings", "base_directory"), root, root);
        string Dir(string key, string fallback) => ExpandDir(ini.Get("Settings", key), baseDir, Path.Combine(baseDir, fallback));

        return new Mo2Instance
        {
            RootPath = root,
            GamePath = Path.GetFullPath(gamePath),
            GameEdition = ini.Get("General", "game_edition"),
            SelectedProfile = profile,
            ModsPath = Dir("mod_directory", "mods"),
            ProfilesPath = Dir("profiles_directory", "profiles"),
            OverwritePath = Dir("overwrite_directory", "overwrite"),
            SkipFileSuffixes = SplitList(ini.Get("Settings", "skip_file_suffixes"), [".mohidden"]),
            SkipDirectories = SplitList(ini.Get("Settings", "skip_directories"), [".git"]),
            EslifierFolder = ini.Get("Plugins", @"ESLifier\ESLifier Folder") is { Length: > 0 } eslifier ? eslifier : null,
            Executables = ReadExecutables(ini),
        };
    }

    /// <summary>The first executable that runs one of these program files (file names, any folder).</summary>
    public Mo2Executable? FindExecutable(params string[] fileNames) =>
        Executables.FirstOrDefault(e => fileNames.Contains(Path.GetFileName(e.Binary), StringComparer.OrdinalIgnoreCase));

    private static IReadOnlyList<Mo2Executable> ReadExecutables(QtIni ini)
    {
        const string section = "customExecutables";
        var list = new List<Mo2Executable>();
        if (!int.TryParse(ini.Get(section, "size"), out int count)) return list;
        for (int i = 1; i <= count; i++)
        {
            if (ini.Get(section, $@"{i}\binary") is not { Length: > 0 } binary) continue;
            binary = binary.Replace('/', '\\');
            list.Add(new Mo2Executable(ini.Get(section, $@"{i}\title") ?? Path.GetFileNameWithoutExtension(binary), binary, ini.Get(section, $@"{i}\arguments") ?? ""));
        }
        return list;
    }

    /// <summary>Finds an instance by walking up from <paramref name="start"/>; null when none is found.</summary>
    public static string? Discover(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, IniFileName))) return dir.FullName;
        }
        return null;
    }

    public Mo2Profile OpenProfile(string? name = null) =>
        Mo2Profile.Load(this, Path.Combine(ProfilesPath, name ?? SelectedProfile));

    /// <summary>Game version from SkyrimSE.exe, e.g. 1.6.1170.0; null when the file cannot be read.</summary>
    public Version? ReadGameVersion()
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(GameExecutablePath);
            return new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    private static string ExpandDir(string? value, string baseDir, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        string expanded = value.Replace("%BASE_DIR%", baseDir, StringComparison.OrdinalIgnoreCase);
        return Path.GetFullPath(expanded);
    }

    private static IReadOnlyList<string> SplitList(string? value, IReadOnlyList<string> fallback) =>
        value is null
            ? fallback
            : value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
