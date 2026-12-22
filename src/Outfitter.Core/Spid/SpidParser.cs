using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Outfitter.Core.Spid;

/// <summary>
/// Reads _DISTR.ini files the way SPID 7.3 does (its LookupConfigs and Defs sources), quirks
/// included: keys are case sensitive, only lines before the first [section] count, "+" is tested
/// before "-" in a filter, unknown traits are ignored.
/// </summary>
public static partial class SpidParser
{
    public const string FileSuffix = "_DISTR.ini";

    private static readonly Dictionary<string, SpidType> Types = Enum.GetValues<SpidType>().ToDictionary(t => t.ToString(), StringComparer.Ordinal);

    [GeneratedRegex(@"\s*\|\s*")] private static partial Regex AroundPipe();
    [GeneratedRegex(@"\s*,\s*")] private static partial Regex AroundComma();
    [GeneratedRegex(@"\b00+([0-9a-fA-F]{1,6})\b")] private static partial Regex LeadingZeros();
    [GeneratedRegex(@"(0x00+)([0-9a-fA-F]+)")] private static partial Regex HexZeros();
    [GeneratedRegex(@"[^0-9A-Za-z]+")] private static partial Regex NonAlphanumeric();
    [GeneratedRegex(@"^\s*[+-]?(\d+(\.\d*)?|\.\d+)")] private static partial Regex LeadingNumber();

    public static SpidFile ParseFile(string name, string mod, string fullPath, IReadOnlyList<string>? hiddenCopies = null) =>
        Parse(name, mod, fullPath, ReadText(File.ReadAllBytes(fullPath)), hiddenCopies);

    public static SpidFile Parse(string name, string mod, string fullPath, string text, IReadOnlyList<string>? hiddenCopies = null)
    {
        var entries = new List<(string Key, SpidEntry Entry)>();
        var groups = new List<SpidExclusiveGroup>();
        var rejected = new List<SpidRejected>();
        bool inSection = false;

        int number = 0;
        foreach (var raw in text.Split('\n'))
        {
            number++;
            string line = raw.Trim().TrimStart('\uFEFF').Trim();
            if (line.Length == 0 || line[0] is ';' or '#') continue;
            var where = new SpidLine(name, mod, number, line);
            if (line[0] == '[')
            {
                inSection = true;
                continue;
            }
            int equals = line.IndexOf('=');
            if (equals <= 0) continue;  // the INI reader skips it without a word
            string key = line[..equals].TrimEnd();
            if (inSection)
            {
                if (LooksLikeType(key)) rejected.Add(new(where, "is below a [section] header: SPID only reads the lines before the first one"));
                continue;
            }

            try
            {
                string value = Sanitize(line[(equals + 1)..].Trim());
                if (key == "ExclusiveGroup")
                {
                    groups.Add(ParseGroup(where, value));
                    continue;
                }
                entries.Add((key, ParseEntry(where, key, value)));
            }
            catch (FormatException ex)
            {
                rejected.Add(new(where, ex.Message));
            }
        }

        // The INI reader keeps keys sorted (ignoring case) and lines of one key in file order.
        var ordered = entries.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => e.Entry).ToList();
        return new SpidFile(name, mod, fullPath, ordered, groups, rejected, hiddenCopies ?? []);
    }

    /// <summary>UTF-8 when valid (with or without BOM), else Windows-1252.</summary>
    public static string ReadText(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        try
        {
            string text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return text.Length > 0 && text[0] == '\uFEFF' ? text[1..] : text;
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>SPID rewrites lines into this form, in the file itself when it changes them.</summary>
    public static string Sanitize(string value)
    {
        if (!value.Contains('~'))
        {
            int dash = value.IndexOf(" - ", StringComparison.Ordinal);
            if (dash >= 0) value = value[..dash] + "~" + value[(dash + 3)..];
        }
        value = AroundPipe().Replace(value, "|");
        value = AroundComma().Replace(value, ",");
        value = LeadingZeros().Replace(value, "0x$1");
        return HexZeros().Replace(value, "0x$2");
    }

    private static SpidEntry ParseEntry(SpidLine where, string key, string value)
    {
        var family = SpidFamily.Normal;
        bool final = false;
        string type = key;

        // "GlobalLinked[Final][Death]X", then "[Final]DeathX", then "[Final]X".
        string linked = type.StartsWith("Global", StringComparison.Ordinal) ? type[6..] : type;
        if (linked.StartsWith("Linked", StringComparison.Ordinal))
        {
            family = SpidFamily.Linked;
            type = linked[6..];
            if (Take(ref type, "Final")) final = true;
            Take(ref type, "Death");
        }
        else
        {
            if (Take(ref type, "Final")) final = true;
            if (Take(ref type, "Death")) family = SpidFamily.Death;
        }

        if (!Types.TryGetValue(type, out var kind))
        {
            var close = Types.Keys.FirstOrDefault(t => t.Equals(type, StringComparison.OrdinalIgnoreCase));
            throw new FormatException(close is null
                ? $"'{key}' is not something SPID distributes"
                : $"'{key}' must be spelled with the case SPID expects ('{key.Replace(type, close, StringComparison.Ordinal)}')");
        }

        var parts = value.Split('|');
        if (parts.Length > (family == SpidFamily.Linked ? 4 : 7)) throw new FormatException("has too many '|' sections");
        if (parts[0].Length == 0) throw new FormatException("names nothing to distribute");

        if (family == SpidFamily.Linked)
        {
            var (linkedChance, linkedDeterministic) = ParseChance(Part(parts, 3));
            return new SpidEntry
            {
                Line = where, Family = family, Type = kind, Final = final, Form = ParseForm(parts[0]),
                Forms = new FormFilters([], [], Split(Part(parts, 1)).Select(ParseForm).ToList()),
                Chance = linkedChance, Deterministic = linkedDeterministic,
            };
        }

        var remarks = new List<string>();
        var strings = ParseStrings(Part(parts, 1), remarks);
        var forms = ParseForms(Part(parts, 2));
        var levels = ParseLevels(Part(parts, 3));
        var traits = ParseTraits(Part(parts, 4), remarks);
        CheckCount(Part(parts, 5), kind);
        var (chance, deterministic) = ParseChance(Part(parts, 6));

        return new SpidEntry
        {
            Line = where, Family = family, Type = kind, Final = final && kind == SpidType.Outfit, Form = ParseForm(parts[0]),
            Strings = strings, Forms = forms, Levels = levels, Traits = traits, Chance = chance, Deterministic = deterministic, Remarks = remarks,
        };
    }

    private static bool Take(ref string text, string prefix)
    {
        if (!text.StartsWith(prefix, StringComparison.Ordinal)) return false;
        text = text[prefix.Length..];
        return true;
    }

    private static string Part(string[] parts, int index) => index < parts.Length ? parts[index] : "";

    /// <summary>CLibUtil's is_valid_entry: empty or "NONE" sections say nothing.</summary>
    internal static bool IsValid(string text) => text.Length > 0 && !text.Contains("NONE", StringComparison.OrdinalIgnoreCase);

    private static string[] Split(string text) => IsValid(text) ? text.Split(',') : [];

    public static FormText ParseForm(string text)
    {
        int tilde = text.IndexOf('~');
        if (tilde >= 0) return new(text, ParseHex(text[..tilde]), text[(tilde + 1)..].Trim(), null);
        if (IsHex(text)) return new(text, ParseHex(text), null, null);
        if (IsPluginName(text)) return new(text, null, text, null);
        return new(text, null, null, text);
    }

    private static bool IsHex(string text) => text.Length > 2 && text[0] == '0' && text[1] is 'x' or 'X' && text[2..].All(Uri.IsHexDigit);

    private static bool IsPluginName(string text) =>
        text.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".esm", StringComparison.OrdinalIgnoreCase) || text.EndsWith(".esl", StringComparison.OrdinalIgnoreCase);

    private static uint ParseHex(string text)
    {
        string digits = text.Trim();
        if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) digits = digits[2..];
        int length = 0;
        while (length < digits.Length && Uri.IsHexDigit(digits[length])) length++;
        if (length is 0 or > 8) throw new FormatException($"'{text}' is not a FormID");
        return uint.Parse(digits.AsSpan(0, length), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static StringFilters ParseStrings(string text, List<string> remarks)
    {
        List<string> all = [], not = [], match = [], any = [];
        foreach (var piece in Split(text))
        {
            if (piece.Length == 0) throw new FormatException("has an empty string filter (two commas in a row, or one at the end)");
            if (piece.Contains('+')) all.AddRange(piece.Split('+'));
            else if (piece[0] == '-') not.Add(piece[1..]);
            else if (piece[0] == '*') any.Add(piece[1..]);
            else match.Add(piece);

            string bare = piece.TrimStart('-', '*');
            if (IsHex(bare) || bare.Contains('~')) remarks.Add($"'{piece}' is a FormID in the text filters, where SPID compares names: it belongs in the next section");
        }
        return new(all, not, match, any);
    }

    private static FormFilters ParseForms(string text)
    {
        List<FormText> all = [], not = [], match = [];
        foreach (var piece in Split(text))
        {
            if (piece.Length == 0) throw new FormatException("has an empty form filter (two commas in a row, or one at the end)");
            if (piece.Contains('+')) all.AddRange(piece.Split('+').Select(ParseForm));
            else if (piece[0] == '-') not.Add(ParseForm(piece[1..]));
            else match.Add(ParseForm(piece));
        }
        return new(all, not, match);
    }

    /// <summary>Whether a lone actor level ("5") is a minimum (checked in game) rather than that exact level.</summary>
    public static bool LoneLevelIsMinimum { get; set; } = true;

    private static LevelFilters ParseLevels(string text)
    {
        LevelRange? actor = null;
        var skills = new List<SkillRange>();
        foreach (var piece in Split(text))
        {
            if (piece.Contains('('))
            {
                bool weight = piece[0] == 'w';
                var tokens = NonAlphanumeric().Replace(weight ? piece[1..] : piece, " ").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length < 2) throw new FormatException($"'{piece}' is not a skill filter such as 14(50/100)");
                int skill = Number(tokens[0]);
                if (skill >= 18) continue;
                skills.Add(new(skill, tokens.Length > 2 ? new(Number(tokens[1]), Number(tokens[2])) : Lone(Number(tokens[1])), weight));
            }
            else
            {
                var bounds = piece.Split('/');
                actor = bounds.Length > 1 ? new(Bound(bounds[0]), Bound(bounds[1])) : Lone(Number(bounds[0]));
            }
        }
        return actor is null && skills.Count == 0 ? LevelFilters.None : new(actor, skills);

        static LevelRange Lone(int value) => LoneLevelIsMinimum ? new(value, null) : new(value, value);
        static int? Bound(string bound) => bound.Length == 0 ? null : Number(bound);
    }

    private static int Number(string text)
    {
        var match = LeadingNumber().Match(text);
        if (!match.Success) throw new FormatException($"'{text}' should be a number");
        return (int)double.Parse(match.Value, CultureInfo.InvariantCulture);
    }

    private static TraitFilters ParseTraits(string text, List<string> remarks)
    {
        var traits = TraitFilters.None;
        if (!IsValid(text)) return traits;
        foreach (var token in text.Split('/'))
        {
            traits = token switch
            {
                "M" or "-F" => traits with { Female = false },
                "F" or "-M" => traits with { Female = true },
                "U" => traits with { Unique = true },
                "-U" => traits with { Unique = false },
                "S" => traits with { Summonable = true },
                "-S" => traits with { Summonable = false },
                "C" => traits with { Child = true },
                "-C" => traits with { Child = false },
                "L" => traits with { Leveled = true },
                "-L" => traits with { Leveled = false },
                "T" => traits with { Teammate = true },
                "-T" => traits with { Teammate = false },
                "D" => traits with { StartsDead = true },
                "-D" => traits with { StartsDead = false },
                _ => Unknown(token),
            };
        }
        return traits;

        TraitFilters Unknown(string token)
        {
            if (token.Trim().Length > 0) remarks.Add($"'{token}' is not a trait SPID knows, so it is ignored" + (token.Contains(',') ? " (traits are separated by '/', not ',')" : ""));
            return traits;
        }
    }

    private static void CheckCount(string text, SpidType type)
    {
        if (!IsValid(text)) return;
        foreach (var bound in type == SpidType.Package ? [text] : text.Split('-', 2)) Number(bound);
    }

    private static (double Chance, bool Deterministic) ParseChance(string text)
    {
        if (!IsValid(text)) return (1, false);
        bool deterministic = text.EndsWith('!');
        if (deterministic) text = text[..^1];
        if (!IsValid(text)) return (1, deterministic);
        var match = LeadingNumber().Match(text);
        if (!match.Success) throw new FormatException($"'{text}' is not a chance");
        return (Math.Max(0, double.Parse(match.Value, CultureInfo.InvariantCulture) / 100), deterministic);
    }

    private static SpidExclusiveGroup ParseGroup(SpidLine where, string value)
    {
        var parts = value.Split('|');
        if (parts.Length < 2 || parts[0].Length == 0 || !IsValid(parts[1])) throw new FormatException("is an exclusive group without a name or members");
        List<FormText> forms = [], excluded = [];
        foreach (var piece in parts[1].Split(','))
        {
            if (piece.Length == 0) continue;
            if (piece[0] == '-') excluded.Add(ParseForm(piece[1..]));
            else forms.Add(ParseForm(piece));
        }
        return new(where, parts[0], forms, excluded);
    }

    private static bool LooksLikeType(string key)
    {
        foreach (var prefix in new[] { "Global", "Linked", "Final", "Death" }) Take(ref key, prefix);
        return key == "ExclusiveGroup" || Types.ContainsKey(key);
    }
}
