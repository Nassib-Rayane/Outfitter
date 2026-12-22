using System.Text;

namespace Stt.Vfs;

/// <summary>
/// Minimal reader for the Qt-flavoured INI files MO2 writes (<c>ModOrganizer.ini</c>, profile
/// <c>settings.ini</c>).
/// </summary>
/// <remarks>
/// Qt stores binary-safe values as <c>@ByteArray(...)</c> with backslashes escaped, quotes values
/// that contain separators, and percent-encodes spaces in keys (<c>Basic%20diagnosis%20plugin</c>).
/// Only reading is needed here, so the rest of QSettings is ignored.
/// </remarks>
public sealed class QtIni
{
    private readonly Dictionary<string, Dictionary<string, string>> _sections = new(StringComparer.OrdinalIgnoreCase);

    public static QtIni Load(string path) => Parse(File.ReadAllLines(path));

    public static QtIni Parse(IEnumerable<string> lines)
    {
        var ini = new QtIni();
        var section = ini.Section("General");

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;

            if (line[0] == '[' && line[^1] == ']')
            {
                section = ini.Section(line[1..^1].Trim());
                continue;
            }

            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string key = Uri.UnescapeDataString(line[..eq].Trim());
            section[key] = DecodeValue(line[(eq + 1)..].Trim());
        }

        return ini;
    }

    public string? Get(string section, string key) =>
        _sections.TryGetValue(section, out var s) && s.TryGetValue(key, out var v) ? v : null;

    public bool GetBool(string section, string key, bool fallback) =>
        Get(section, key) is { } v ? v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" : fallback;

    private Dictionary<string, string> Section(string name)
    {
        if (!_sections.TryGetValue(name, out var s)) _sections[name] = s = new(StringComparer.OrdinalIgnoreCase);
        return s;
    }

    private static string DecodeValue(string value)
    {
        const string byteArray = "@ByteArray(";
        if (value.StartsWith(byteArray, StringComparison.Ordinal) && value.EndsWith(')'))
            return Unescape(value[byteArray.Length..^1]);

        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return Unescape(value[1..^1]);

        return value;
    }

    private static string Unescape(string value)
    {
        if (value.IndexOf('\\') < 0) return value;

        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                char next = value[++i];
                sb.Append(next switch
                {
                    'n' => '\n',
                    't' => '\t',
                    '0' => '\0',
                    _ => next, // \\ and \" collapse to the escaped character
                });
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }
}
