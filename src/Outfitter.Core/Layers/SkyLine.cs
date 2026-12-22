using Outfitter.Core.Spid;
using Stt.Vfs;

namespace Outfitter.Core.Layers;

public enum SkyCategory { Race, Npc, Outfit }

/// <summary>One SkyPatcher line about NPCs, their races or outfits, and what came of it.</summary>
public sealed class SkyLine
{
    public required SkyCategory Category { get; init; }
    public required string File { get; init; }
    public required string Mod { get; init; }
    public required string FullPath { get; init; }
    public required int Number { get; init; }
    public required string Text { get; init; }

    /// <summary>"key=value" parts, keys in lower case.</summary>
    public required IReadOnlyList<(string Key, string Value)> Parts { get; init; }

    /// <summary>NPC records or outfits the line changed.</summary>
    public int Matched { get; internal set; }

    /// <summary>NPCs whose outfit from this line another line replaced afterwards.</summary>
    public int Overridden { get; internal set; }

    /// <summary>What stops the line, or part of it.</summary>
    public List<string> Problems { get; } = [];

    public string? this[string key] => Parts.FirstOrDefault(p => p.Key == key).Value;

    /// <summary>Whether the line decides what NPCs wear.</summary>
    public bool AboutOutfits => Category == SkyCategory.Outfit || Parts.Any(p => p.Key is "outfitdefault" or "outfitsleep" or "forceequip");

    public static IReadOnlyList<SkyLine> ReadAll(VirtualFileSystem vfs)
    {
        const string root = @"skse\plugins\skypatcher\";
        var files = vfs.EnumerateLoose(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase) && p.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
            .Select(f => (File: f, Name: f.Path[root.Length..]))
            .Select(f => (f.File, f.Name, Category: CategoryOf(f.Name)))
            .Where(f => f.Category is not null)
            .OrderBy(f => f.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ToList();

        var lines = new List<SkyLine>();
        foreach (var (file, name, category) in files)
        {
            int number = 0;
            foreach (var raw in SpidParser.ReadText(System.IO.File.ReadAllBytes(file.FullPath!)).Split('\n'))
            {
                number++;
                if (Parse(category!.Value, name, file.Mod, file.FullPath!, number, raw) is { } line) lines.Add(line);
            }
        }
        return lines;
    }

    private static SkyCategory? CategoryOf(string name)
    {
        if (name.StartsWith(@"race\", StringComparison.OrdinalIgnoreCase)) return SkyCategory.Race;
        if (name.StartsWith(@"npc\", StringComparison.OrdinalIgnoreCase)) return SkyCategory.Npc;
        return name.StartsWith(@"outfit\", StringComparison.OrdinalIgnoreCase) ? SkyCategory.Outfit : null;
    }

    public static SkyLine? Parse(SkyCategory category, string file, string mod, string fullPath, int number, string raw)
    {
        string text = raw.Trim().TrimStart('\uFEFF').Trim();
        if (text.Length == 0 || text[0] is ';' or '#' or '[' or '=' || !text.Contains('=')) return null;
        var parts = new List<(string, string)>();
        foreach (var part in text.Split(':'))
        {
            int equals = part.IndexOf('=');
            if (equals > 0) parts.Add((part[..equals].Trim().ToLowerInvariant(), part[(equals + 1)..].Trim()));
        }
        return parts.Count == 0 ? null : new SkyLine { Category = category, File = file, Mod = mod, FullPath = fullPath, Number = number, Text = text, Parts = parts };
    }
}
