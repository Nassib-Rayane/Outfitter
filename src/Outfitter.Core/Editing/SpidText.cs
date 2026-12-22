using System.Globalization;
using System.Text;
using Outfitter.Core.Spid;

namespace Outfitter.Core.Editing;

/// <param name="Lost">Changes whose line is no longer in the file.</param>
/// <param name="Changed">The changes made, by the number of their line in the new file.</param>
public sealed record Rewritten(byte[] Content, IReadOnlyList<EditedLine> Lost, IReadOnlyDictionary<int, EditedLine> Changed);

/// <summary>Reads and rewrites the text of _DISTR.ini files, leaving everything else in them as it was.</summary>
public static class SpidText
{
    public const string Mark = "; [Outfitter]";

    /// <summary>Lines are the same when SPID reads them the same: it tidies the spacing of files itself.</summary>
    public static bool Same(string a, string b) => a == b || Key(a) == Key(b);

    private static string Key(string line)
    {
        int equals = line.IndexOf('=');
        return equals < 0 ? line.Trim() : line[..equals].Trim() + "=" + SpidParser.Sanitize(line[(equals + 1)..].Trim());
    }

    public static IEnumerable<(int Number, string Text)> Lines(string path) => Lines(File.ReadAllBytes(path));

    public static IEnumerable<(int Number, string Text)> Lines(byte[] bytes) =>
        SpidParser.ReadText(bytes).Split('\n').Select((line, i) => (i + 1, line.Trim().TrimStart('\uFEFF').Trim()));

    /// <summary>The line with another chance, padded with NONE where sections are missing.</summary>
    public static string WithChance(string line, double percent)
    {
        int equals = line.IndexOf('=');
        var parts = SpidParser.Sanitize(line[(equals + 1)..].Trim()).Split('|').ToList();
        bool deterministic = parts.Count > 6 && parts[6].EndsWith('!');
        while (parts.Count < 7) parts.Add("NONE");
        for (int i = 1; i < 6; i++)
            if (parts[i].Length == 0) parts[i] = "NONE";
        parts[6] = Percent(percent) + (deterministic ? "!" : "");
        return $"{line[..equals].TrimEnd()} = {string.Join('|', parts)}";
    }

    public static string Percent(double percent) => Math.Round(Math.Clamp(percent, 0, 100), 3).ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The file with the changes made; each changed line keeps its original above it as a comment.</summary>
    public static Rewritten Rewrite(byte[] original, IEnumerable<EditedLine> edits)
    {
        string text = SpidParser.ReadText(original);
        string end = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var lost = new List<EditedLine>();
        var changes = new SortedDictionary<int, (EditedLine Edit, string[] Lines)>();
        foreach (var edit in edits)
        {
            var found = Enumerable.Range(0, lines.Count).Where(i => Same(lines[i].Trim().TrimStart('\uFEFF').Trim(), edit.Text)).ToList();
            if (edit.Occurrence >= found.Count)
            {
                lost.Add(edit);
                continue;
            }
            int index = found[edit.Occurrence];
            string line = lines[index].Trim();
            changes[index] = (edit, edit.Percent is { } percent ? [$"{Mark} was: {line}", WithChance(line, percent)] : [$"{Mark} off: {line}"]);
        }
        var changed = new Dictionary<int, EditedLine>();
        int shift = 0;
        foreach (var (index, (edit, replaced)) in changes)
        {
            shift += replaced.Length - 1;
            changed[index + 1 + shift] = edit;
        }
        var result = string.Join(end, lines.SelectMany((line, i) => changes.TryGetValue(i, out var change) ? change.Lines : [line]));
        return new(Encode(original, result), lost, changed);
    }

    private static byte[] Encode(byte[] original, string text)
    {
        if (original.AsSpan().StartsWith(Encoding.UTF8.Preamble)) return [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(text)];
        if (original.Length >= 2 && original[0] == 0xFF && original[1] == 0xFE) return [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];
        try
        {
            new UTF8Encoding(false, throwOnInvalidBytes: true).GetCharCount(original);
            return Encoding.UTF8.GetBytes(text);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetBytes(text);
        }
    }
}
