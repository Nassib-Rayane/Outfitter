using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Layers;
using Outfitter.Core.Simulation;
using Outfitter.Core.World;

namespace Outfitter.Core.Analysis;

/// <summary>A line that targets an NPC, in the order SPID tries them.</summary>
/// <param name="Open">Percent of the time the NPC is still undressed when SPID gets there.</param>
/// <param name="Wins">Percent of the time this line dresses the NPC.</param>
public sealed record NpcRule(Distribution Line, double Targeted, double Open, double Wins);

/// <summary>What an NPC ends up wearing and every step that leads there.</summary>
public sealed class NpcReport
{
    public required NpcRecord Npc { get; init; }

    /// <summary>What the game picks for it when it is built on leveled lists: names and odds in percent.</summary>
    public required IReadOnlyList<(string Name, double Percent)> Picks { get; init; }

    /// <summary>NPC records its default outfit comes from (itself, or its template's picks), with their steps.</summary>
    public required IReadOnlyList<(NpcRecord Source, FormKey Outfit, double Percent, IReadOnlyList<LayerStep> Steps)> Defaults { get; init; }
    public required IReadOnlyList<NpcRule> Rules { get; init; }
    public required double KeepsDefault { get; init; }

    /// <summary>The tool that changed the NPC's own outfit, when that keeps every SPID line from dressing it.</summary>
    public required string? KeepsSpidOut { get; init; }
    public required int Placed { get; init; }

    public static NpcReport For(OutfitAnalysis analysis, FormKey npc)
    {
        var population = analysis.Population;
        var scope = population.OfRoot(npc);
        var result = analysis.Simulator.Run(population.RecordWeight, scope);
        double total = result.Total <= 0 ? 1 : result.Total;
        var variants = scope.Indices().Select(i => population.Variants[i]).ToList();
        return new NpcReport
        {
            Npc = variants[0].Root,
            Placed = analysis.Setup.Placed.Of(npc),
            Picks = variants.Where(v => v.Leveled).GroupBy(v => $"{v.Name} [{v.Picks[0].EditorId}]").Select(g => (g.Key, g.Sum(v => v.Weight) / total * 100)).OrderByDescending(p => p.Item2).ToList(),
            Defaults = variants.GroupBy(v => v.Inventory).Select(g => (g.Key, g.Key.Outfit, g.Sum(v => v.Weight) / total * 100, analysis.Setup.Layers.StepsOf(g.Key))).OrderByDescending(d => d.Item3).ToList(),
            Rules = result.Rules.Select((r, i) => (Share: r, Index: i)).Where(r => r.Share.Matched > 0)
                .Select(r => new NpcRule(analysis.OfRule(r.Index), r.Share.Matched / total * 100, r.Share.Open * 100, r.Share.Won / total * 100)).ToList(),
            KeepsDefault = result.KeptDefault / total * 100,
            KeepsSpidOut = scope.Indices().All(i => population.KeepsSpidOut[i]) ? analysis.Setup.Layers.StepsOf(variants[0].Root).LastOrDefault(s => s.By != "Plugin")?.By : null,
        };
    }

    /// <summary>NPC records whose name or EditorID is the text, or else contains it; a FormID works too.</summary>
    public static IReadOnlyList<NpcRecord> Search(OutfitAnalysis analysis, string text, int limit = 50)
    {
        var npcs = analysis.Setup.Layers.Npcs;
        if (FormKey.TryFactory(text, out var key) && npcs.TryGetValue(key, out var byKey)) return [byKey];
        var known = npcs.Values.Where(n => !n.IsPreset);
        var exact = known.Where(n => text.Equals(n.Name, StringComparison.OrdinalIgnoreCase) || text.Equals(n.EditorId, StringComparison.OrdinalIgnoreCase)).ToList();
        var found = exact.Count > 0 ? exact : known.Where(n => n.Name?.Contains(text, StringComparison.OrdinalIgnoreCase) == true || n.EditorId?.Contains(text, StringComparison.OrdinalIgnoreCase) == true);
        return found.OrderByDescending(n => analysis.Setup.Placed.Of(n.Key)).ThenBy(n => n.EditorId).Take(limit).ToList();
    }
}
