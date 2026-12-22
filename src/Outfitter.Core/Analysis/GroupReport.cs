using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Simulation;

namespace Outfitter.Core.Analysis;

/// <summary>An outfit worn in a group, and the lines that give it.</summary>
/// <param name="Percent">Share of the group's NPCs wearing it.</param>
/// <param name="Lines">Null for the default outfits, which no line gives.</param>
public sealed record GroupOutfit(FormKey Outfit, string Name, string? Mod, double Percent, double Npcs, IReadOnlyList<(Distribution Line, double Percent)>? Lines);

/// <summary>What the NPCs of a group wear, in shares of the group.</summary>
public sealed class GroupReport
{
    public required string Name { get; init; }

    /// <summary>NPCs of the group placed in the world (of NPC records when none is placed).</summary>
    public required double Npcs { get; init; }
    public required int Records { get; init; }

    /// <summary>False when the group's NPCs only appear through quests or scripts.</summary>
    public required bool Placed { get; init; }
    public required IReadOnlyList<GroupOutfit> Distributed { get; init; }
    public required IReadOnlyList<GroupOutfit> Defaults { get; init; }

    public double DefaultPercent => Defaults.Sum(d => d.Percent);

    public static GroupReport For(OutfitAnalysis analysis, NpcGroup group, bool? female = null)
    {
        var population = analysis.Population;
        var members = group.Members(analysis);
        if (female is { } sex)
        {
            if (sex) members.And(population.Female);
            else members.AndNot(population.Female);
        }
        return For(analysis, group.Name, members);
    }

    public static GroupReport For(OutfitAnalysis analysis, string name, BitSet members)
    {
        var world = analysis.Setup.World;
        var population = analysis.Population;
        bool placed = members.Indices().Any(i => population.PlacedWeight[i] > 0);
        var result = analysis.Simulator.Run(placed ? population.PlacedWeight : population.RecordWeight, members);
        double total = result.Total > 0 ? result.Total : 1;
        string? ModOf(FormKey outfit) => outfit.IsNull ? null : world.ModOf(outfit.ModKey.FileName);

        return new GroupReport
        {
            Name = name, Npcs = result.Total, Placed = placed, Records = members.Indices().Select(i => population.Variants[i].Root.Key).Distinct().Count(),
            Distributed = result.Rules.Select((share, i) => (Won: share.Won, Line: analysis.OfRule(i))).Where(r => r.Won > 0).GroupBy(r => r.Line.Outfit)
                .Select(g => new GroupOutfit(g.Key, world.Describe(g.Key), ModOf(g.Key), g.Sum(r => r.Won) / total * 100, g.Sum(r => r.Won),
                    g.Select(r => (r.Line, r.Won / total * 100)).OrderByDescending(r => r.Item2).ToList()))
                .OrderByDescending(o => o.Percent).ToList(),
            Defaults = result.Defaults.Where(d => d.Value > 0).Select(d => new GroupOutfit(d.Key, d.Key.IsNull ? "(no outfit)" : world.Describe(d.Key), ModOf(d.Key), d.Value / total * 100, d.Value, null))
                .OrderByDescending(o => o.Percent).ToList(),
        };
    }
}
