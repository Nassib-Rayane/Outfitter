using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core.World;

namespace Outfitter.Core.InGame;

/// <summary>What SPID says it gave an actor.</summary>
/// <param name="Outfit">Null when it left the actor in its own outfit.</param>
/// <param name="File">The INI the outfit comes from.</param>
public sealed record SpidDecision(string Reference, string Name, FormKey? Outfit, string? File);

/// <summary>SPID's own log, which names every actor it dressed since the game started, and with what.</summary>
public static partial class SpidLog
{
    public const string FileName = "po3_SpellPerkItemDistributor.log";

    /// <summary>
    /// For one more actor of an NPC already handled, SPID writes the outfit without saying who gets it.
    /// Such an entry comes 20 ms or more after the one before; those of one actor within 3 ms.
    /// </summary>
    private const int SameActor = 10;

    // [12:40:38:108] [📦] Distribution for DrifaRef [ACHR:0001336B] (Base: Drifa "Drifa" [NPC_:0001336A])
    [GeneratedRegex(@"^\[[\d:]+\] \[📦\] Distribution for .*?\[ACHR:([0-9A-F]{8})\] \(Base: (.*) \[NPC_:[0-9A-F]{8}\]\)")] private static partial Regex Header();
    [GeneratedRegex(@"^\[[\d:]+\] \[📦\] \t\t.*\[OTFT:([0-9A-F]{8})\] @ (.*)$")] private static partial Regex Given();
    [GeneratedRegex(@"^\[[\d:]+\] \[📦\] \t(\S+)\s*$")] private static partial Regex Section();

    /// <summary>The log, when it is about the same game as a session.</summary>
    public static string? For(ProbeSession session, string skseLogFolder)
    {
        string path = Path.Combine(skseLogFolder, FileName);
        bool latest = ProbeSession.Files(skseLogFolder).FirstOrDefault() is { } newest && Path.GetFileName(newest) == Path.GetFileName(session.Path);
        return latest && File.Exists(path) && File.GetLastWriteTime(path) >= session.Started ? path : null;
    }

    /// <summary>The last decision about each actor, by reference written as OutfitterProbe writes it.</summary>
    public static IReadOnlyDictionary<string, SpidDecision> Read(string path, GameWorld world)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        var lines = new List<string>();
        while (reader.ReadLine() is { } line) lines.Add(line);
        return Parse(lines, id => world.KeyOfRuntime(id));
    }

    internal static IReadOnlyDictionary<string, SpidDecision> Parse(IEnumerable<string> lines, Func<uint, FormKey?> keyOf)
    {
        var decisions = new Dictionary<string, SpidDecision>();
        string? current = null;
        bool outfits = false;
        double before = 0;
        foreach (var line in lines)
        {
            if (!line.Contains("[📦]", StringComparison.Ordinal)) continue;
            double now = Time(line), gap = now - before;
            before = now;
            if (Header().Match(line) is { Success: true } header)
            {
                current = Reference(header.Groups[1].Value);
                decisions[current] = new(current, header.Groups[2].Value, null, null);
                outfits = false;
            }
            else if (line.Contains("Distribution for", StringComparison.Ordinal)) current = null;  // an actor SPID dresses as it dies
            else if (Section().Match(line) is { Success: true } section) 
            {
                outfits = section.Groups[1].Value == "OTFT";
                if (gap > SameActor) current = null;
            }
            else if (outfits && current is not null && decisions[current].Outfit is null && Given().Match(line) is { Success: true } given)
                decisions[current] = decisions[current] with { Outfit = keyOf(Id(given.Groups[1].Value)), File = given.Groups[2].Value.Trim() };
        }
        return decisions;

        string Reference(string id) => keyOf(Id(id)) is { } key ? key.ToString() : id;
        // [hours:minutes:seconds:milliseconds]
        static double Time(string line) => TimeSpan.TryParseExact(line.AsSpan(1, Math.Max(0, line.IndexOf(']') - 1)), @"hh\:mm\:ss\:fff", null, out var time) ? time.TotalMilliseconds : 0;
        static uint Id(string hex) => Convert.ToUInt32(hex, 16);
    }
}
