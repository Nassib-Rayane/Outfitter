namespace Stt.Vfs;

/// <summary>
/// The game's INI settings as the engine sees them: Skyrim.ini, then SkyrimPrefs.ini, then
/// SkyrimCustom.ini, each overriding the previous one.
/// </summary>
public sealed class GameIni
{
    private readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> LoadedFiles { get; private set; } = [];

    public static GameIni Load(string folder)
    {
        var ini = new GameIni();
        var loaded = new List<string>();
        foreach (var name in new[] { "Skyrim.ini", "SkyrimPrefs.ini", "SkyrimCustom.ini" })
        {
            string path = Path.Combine(folder, name);
            if (!File.Exists(path)) continue;
            ini.Merge(File.ReadAllLines(path));
            loaded.Add(path);
        }
        ini.LoadedFiles = loaded;
        return ini;
    }

    public static GameIni Parse(IEnumerable<string> lines)
    {
        var ini = new GameIni();
        ini.Merge(lines);
        return ini;
    }

    public string? Get(string section, string key) =>
        _sections.TryGetValue(section, out var s) && s.TryGetValue(key, out var v) ? v : null;

    public int? GetInt(string section, string key)
    {
        var value = Get(section, key);
        if (value is null) return null;
        int comment = value.IndexOf(';');
        if (comment >= 0) value = value[..comment];
        return int.TryParse(value.Trim(), out int n) ? n : null;
    }

    private void Merge(IEnumerable<string> lines)
    {
        Dictionary<string, string>? section = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;

            if (line[0] == '[' && line.EndsWith(']'))
            {
                string name = line[1..^1].Trim();
                if (!_sections.TryGetValue(name, out section)) _sections[name] = section = new(StringComparer.OrdinalIgnoreCase);
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0 || section is null) continue;
            section[line[..eq].Trim()] = line[(eq + 1)..].Trim();
        }
    }
}
