using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Analysis;
using Outfitter.Core.Simulation;
using Outfitter.Core.Spid;
using Outfitter.Core.World;

namespace Outfitter.Core.InGame;

/// <summary>How often an outfit was expected and seen over the actors met in game.</summary>
/// <param name="Outfit">Null key: NPCs that keep their own outfit.</param>
/// <param name="Luck">Chance from 0 to 1 of a count at least this far off, the prediction being right.</param>
public sealed record OutfitCount(FormKey Outfit, double Expected, int Seen, double Luck)
{
    /// <summary>Hundreds of outfits are compared at once, so one in a hundred would be no news.</summary>
    public bool IsAccident => Luck >= 0.001;

    public static OutfitCount From(FormKey outfit, IReadOnlyList<double> odds, int seen)
    {
        double mean = odds.Sum();
        // up[k]: chance that k of the actors looked at so far wear it, for k up to the count seen.
        var up = new double[seen + 1];
        up[0] = 1;
        foreach (double p in odds)
        {
            for (int k = seen; k > 0; k--) up[k] = up[k] * (1 - p) + up[k - 1] * p;
            up[0] *= 1 - p;
        }
        double atMost = up.Sum();
        return new(outfit, mean, seen, Math.Clamp(seen > mean ? 1 - atMost + up[seen] : atMost, 0, 1));
    }
}

/// <summary>An actor given an outfit the prediction gives it no chance of having.</summary>
/// <param name="Outfit">Null when it kept its own.</param>
public sealed record Surprise(MetActor Actor, FormKey? Outfit);

/// <summary>Sets what OutfitterProbe saw in game against what the analysis predicts.</summary>
public sealed class GameComparison
{
    public required int NpcsCompared { get; init; }
    public required IReadOnlyList<(FormKey Npc, FormKey Predicted, FormKey Seen)> WrongDefaults { get; init; }
    public required int OutfitsCompared { get; init; }
    public required IReadOnlyList<FormKey> WrongContents { get; init; }
    public required int ActorsCompared { get; init; }

    /// <summary>Actors whose outfit is known from SPID's log rather than from what they wear.</summary>
    public required int FromSpidLog { get; init; }

    /// <summary>Actors met whose NPC the analysis does not know at this player level.</summary>
    public required IReadOnlyList<MetActor> Unknown { get; init; }
    public required IReadOnlyList<OutfitCount> Outfits { get; init; }
    public required IReadOnlyList<Surprise> Surprises { get; init; }

    /// <summary>Keyword lines whose NPCs differ: line, actors that should have the keyword and do not, and the reverse.</summary>
    public required IReadOnlyList<(string Keyword, int Expected, int Missing, int Extra, ProbeActor Example)> Keywords { get; init; }
    public required int KeywordChecks { get; init; }

    private const int RareDraws = 2048;

    public static GameComparison Compare(OutfitAnalysis analysis, ProbeSession session, IReadOnlyDictionary<string, SpidDecision>? decisions = null)
    {
        var layers = analysis.Setup.Layers;
        var population = analysis.Population;
        var wrongDefaults = session.NpcOutfits.Where(p => layers.Npcs.TryGetValue(p.Key, out var npc) && npc.Outfit != p.Value && !TakesTemplateOutfit(npc))
            .Select(p => (p.Key, layers.Npcs[p.Key].Outfit, p.Value)).ToList();
        var wrongContents = session.OutfitItems.Where(p => layers.Outfits.TryGetValue(p.Key, out var outfit) && !outfit.Items.Order(Comparer).SequenceEqual(p.Value.Order(Comparer)))
            .Select(p => p.Key).ToList();

        var handedOut = analysis.Simulator.OutfitRules.Select(r => r.Form).Append(FormKey.Null).ToHashSet();
        var odds = new Dictionary<FormKey, List<double>>();
        var seen = new Dictionary<FormKey, int>();
        var unknown = new List<MetActor>();
        var looks = session.Actors.GroupBy(a => a.Reference).ToDictionary(g => g.Key, g => g.Last());
        var surprises = new List<Surprise>();
        var variants = new List<(ProbeActor Actor, int Variant)>();
        int compared = 0, fromLog = 0;
        foreach (var group in session.Met.Values.GroupBy(a => (a.Root, a.Pick)))
        {
            var scope = population.OfRoot(group.Key.Root);
            if (!group.Key.Pick.IsNull)
            {
                foreach (int i in scope.Indices().ToList())
                    if (!population.Variants[i].Picks.Any(p => p.Key == group.Key.Pick)) scope[i] = false;
            }
            if (!scope.Any())
            {
                unknown.AddRange(group);
                continue;
            }
            int first = scope.Indices().First();
            variants.AddRange(group.Where(a => looks.ContainsKey(a.Reference)).Select(a => (looks[a.Reference], first)));

            var chances = Chances(analysis.Simulator.Run(population.RecordWeight, scope));
            Dictionary<FormKey, double>? closer = null;

            foreach (var actor in group)
            {
                if (Outcome(actor) is not { } outfit) continue;
                // Its own outfit, unless only a line can have given it.
                if (looks.TryGetValue(actor.Reference, out var look) && outfit == look.DefaultOutfit && chances[FormKey.Null] > 0) outfit = FormKey.Null;
                compared++;
                seen[outfit] = seen.GetValueOrDefault(outfit) + 1;
                foreach (var (possible, chance) in chances)
                {
                    if (!odds.TryGetValue(possible, out var list)) odds[possible] = list = [];
                    list.Add(chance);
                }
                // An outfit that hinges on a rare keyword may never come up in the usual number of draws.
                if (chances.GetValueOrDefault(outfit) < 1e-9
                    && (!handedOut.Contains(outfit) || (closer ??= Chances(analysis.Simulator.Run(population.RecordWeight, scope, RareDraws))).GetValueOrDefault(outfit) < 1e-9)) surprises.Add(new(actor, outfit.IsNull ? null : outfit));
            }

            Dictionary<FormKey, double> Chances(SimulationResult result)
            {
                var chances = new Dictionary<FormKey, double> { [FormKey.Null] = result.Defaults.Values.Sum() / result.Total };
                for (int r = 0; r < result.Rules.Length; r++)
                {
                    if (result.Rules[r].Won <= 0) continue;
                    var outfit = analysis.Simulator.OutfitRules[r].Form;
                    chances[outfit] = chances.GetValueOrDefault(outfit) + result.Rules[r].Won / result.Total;
                }
                return chances;
            }

            // SPID's word, except where it is known not to be followed; else what the actor wears.
            FormKey? Outcome(MetActor actor)
            {
                if (!population.KeepsSpidOut[first] && decisions?.GetValueOrDefault(actor.Reference) is { } decision)
                {
                    fromLog++;
                    return decision.Outfit ?? FormKey.Null;
                }
                // An actor wearing nothing from any outfit says nothing about which one it was given.
                return looks.GetValueOrDefault(actor.Reference)?.WornOutfit;
            }
        }

        return new GameComparison
        {
            NpcsCompared = session.NpcOutfits.Keys.Count(k => layers.Npcs.TryGetValue(k, out var npc) && !TakesTemplateOutfit(npc)), WrongDefaults = wrongDefaults, OutfitsCompared = session.OutfitItems.Count, WrongContents = wrongContents,
            ActorsCompared = compared, FromSpidLog = fromLog, Unknown = unknown, Surprises = surprises,
            Outfits = [.. odds.Keys.Union(seen.Keys).Select(o => OutfitCount.From(o, odds.GetValueOrDefault(o) ?? [], seen.GetValueOrDefault(o))).OrderByDescending(o => Math.Max(o.Expected, o.Seen))],
            Keywords = CompareKeywords(analysis, variants, out int checks), KeywordChecks = checks,
        };
    }

    /// <summary>
    /// Whether an NPC's outfit comes from a leveled list, once an actor appears: its record says
    /// nothing about it.
    /// </summary>
    public static bool TakesTemplateOutfit(NpcRecord npc) =>
        !npc.Template.IsNull && npc.TemplateFlags.HasFlag(Mutagen.Bethesda.Skyrim.NpcConfiguration.TemplateFlag.Inventory);

    private static readonly Comparer<FormKey> Comparer = Comparer<FormKey>.Create((a, b) => string.CompareOrdinal(a.ToString(), b.ToString()));

    private static List<(string, int, int, int, ProbeActor)> CompareKeywords(OutfitAnalysis analysis, List<(ProbeActor Actor, int Variant)> actors, out int checks)
    {
        var result = new List<(string, int, int, int, ProbeActor)>();
        var keywords = actors.Select(a => (a.Actor, a.Variant, Has: a.Actor.Keywords.ToHashSet(StringComparer.OrdinalIgnoreCase), OfRace: OfRace(a.Variant))).ToList();
        checks = 0;
        foreach (var (keyword, bits) in analysis.Simulator.CertainKeywords())
        {
            int expected = 0, missing = 0, extra = 0;
            ProbeActor? example = null;
            foreach (var (actor, variant, has, ofRace) in keywords)
            {
                if (ofRace.Contains(keyword)) continue;  // the probe only reads the NPC's own
                checks++;
                bool should = bits[variant], does = has.Contains(keyword);
                if (should) expected++;
                if (should == does) continue;
                if (should) missing++;
                else extra++;
                example ??= actor;
            }
            if (example is not null) result.Add((keyword, expected, missing, extra, example));
        }
        return result;

        HashSet<string> OfRace(int variant)
        {
            var layers = analysis.Setup.Layers;
            var race = layers.Races.GetValueOrDefault(analysis.Population.Variants[variant].Traits.Race);
            return (race?.Keywords ?? []).Select(k => layers.World.Find(k)?.EditorId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }
}
