using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Editing;
using Outfitter.Core.Layers;
using Outfitter.Core.Simulation;
using Outfitter.Core.Spid;
using Outfitter.Core.World;

namespace Outfitter.Core.Analysis;

/// <summary>What takes NPCs from a line, and how many: another line, or null for a tool SPID steps back for.</summary>
public sealed record Blocker(Distribution? By, double Percent)
{
    public string Name => By?.OutfitName ?? "their own outfit";
    public string Mod => By?.Mod ?? "set by SkyPatcher or Dynamic NPCs";
}

/// <summary>What a line that is not written yet would meet.</summary>
/// <param name="Npcs">NPCs it could dress.</param>
/// <param name="Unreachable">NPCs it targets that SPID leaves alone, since another tool changed their outfit.</param>
/// <param name="Placed">Whether both count NPCs placed in the world, and not just records.</param>
/// <param name="Open">Share of the first still undressed when SPID gets to the line.</param>
public sealed record Trial(double Npcs, double Unreachable, bool Placed, double Open);

/// <summary>The NPCs of a setup at one player level: slow to build, and the same whatever lines are changed.</summary>
public sealed class Populations(Setup setup, int playerLevel)
{
    public Setup Setup { get; } = setup;
    public Population AtLevel { get; } = new(setup.Layers, setup.Placed, playerLevel);
    internal Lazy<Population> AnyLevel { get; } = new(() => new(setup.Layers, setup.Placed, null));
}

/// <summary>Everything the interface shows, computed for one player level and one state of the files.</summary>
public sealed class OutfitAnalysis
{
    /// <summary>A line giving less than this share of what it announces is called weakened.</summary>
    private const double WeakenedBelow = 0.5;

    /// <summary>Below this share of its NPCs, in percent, an outfit is never seen in practice.</summary>
    private const double NeverBelow = 0.005;

    public Setup Setup { get; }
    public Population Population { get; }
    public SpidSimulator Simulator { get; }

    /// <summary>The files as SPID would read them with the user's changes.</summary>
    public IReadOnlyList<SpidFile> Files { get; }

    /// <summary>The same lines over the NPCs of every level, to tell "not at this level" from "never".</summary>
    private readonly Lazy<SpidSimulator> _anyLevel;
    private readonly OutputPlan? _plan;

    public IReadOnlyList<Distribution> Distributions { get; }

    /// <summary>True for a line meant for women only, false for men only.</summary>
    public bool? SexOf(Distribution line) => line.Rule >= 0 ? Simulator.OutfitRules[line.Rule].Entry.Traits.Female : null;

    /// <summary>The ways an NPC turns up at this level; with a line, only those it targets.</summary>
    public IEnumerable<NpcVariant> VariantsOf(FormKey npc, Distribution? line = null)
    {
        var members = Population.OfRoot(npc);
        if (line is { Rule: >= 0 }) members.And(Simulator.Targets(line.Rule));
        return members.Indices().Select(i => Population.Variants[i]);
    }

    /// <summary>By SPID outfit line, in the order SPID tries them.</summary>
    private readonly Distribution[] _byRule;

    private GameWorld World => Setup.World;

    /// <param name="plan">The user's changes, seen as if they were already applied.</param>
    public OutfitAnalysis(Populations populations, OutputPlan? plan = null, IProgress<string>? log = null)
    {
        Setup = populations.Setup;
        Population = populations.AtLevel;
        Files = plan is null ? Setup.SpidFiles : OutputMod.Preview(plan, Setup.SpidFiles);
        _plan = plan;
        log?.Report($"Simulating {Population.Count:N0} NPC variants at level {Population.PlayerLevel}...");
        Simulator = new SpidSimulator(Setup.Layers, Population, Files);
        _anyLevel = new(() => new SpidSimulator(Setup.Layers, populations.AnyLevel.Value, Files));

        SimulationResult placed = null!, records = null!;
        Parallel.Invoke(
            () => placed = Simulator.Run(Population.PlacedWeight),
            () => records = Simulator.Run(Population.RecordWeight),
            () => _ = _anyLevel.Value);

        log?.Report("Judging every line...");
        _byRule = new Distribution[Simulator.OutfitRules.Count];
        Parallel.For(0, _byRule.Length, i => _byRule[i] = Working(i, placed.Rules[i], records.Rules[i]));
        Distributions = [.. _byRule, .. SwitchedOff(), .. BrokenSpid(), .. SkyPatcher()];
        log?.Report($"{Distributions.Count:N0} lines judged.");
    }

    public Distribution OfRule(int rule) => _byRule[rule];

    private Distribution Working(int index, RuleShare placed, RuleShare records)
    {
        var rule = Simulator.OutfitRules[index];
        // Judge on the NPCs met in the world; on all records when none is placed.
        var share = placed.Matched > 0 ? placed : records;
        double declared = rule.Entry.Percent, planned = share.PlannedChance * 100, real = share.RealChance * 100;
        var (state, reason) = (DistributionState.Works, "");
        if (records.Matched <= 0) (state, reason) = WhyNoNpc(index);
        else if (declared <= 0) (state, reason) = (DistributionState.NoEffect, "has a chance of 0 %");
        else if (planned < NeverBelow) (state, reason) = (DistributionState.NoEffect, "earlier lines of the same mod always win");
        else if (real < planned * WeakenedBelow)
        {
            double kept = KeptOut(index);
            bool never = real < NeverBelow;
            state = never ? DistributionState.NoEffect : DistributionState.Weakened;
            reason = kept > 0.995 ? "SkyPatcher or Dynamic NPCs changed the outfit of the NPCs it targets, and SPID then never dresses them"
                : (never ? "lines of other mods always win" : $"lines of other mods leave it {real / planned * 100:0} % of what its mod planned")
                  + (kept > 0.05 ? $"; {kept * 100:0} % of its NPCs keep the outfit SkyPatcher or Dynamic NPCs gave them" : "");
        }
        else if (planned < declared * WeakenedBelow) reason = $"earlier lines of the same mod already dress {(1 - planned / declared) * 100:0} % of its NPCs";
        var remarks = rule.Remarks;
        if (MissingPieces(rule.Form) is { } missing)
        {
            if (Setup.Layers.Outfits[rule.Form].Items.Length == 0) (state, reason) = (DistributionState.Broken, $"{missing}: NPCs who get it wear nothing at all");
            else remarks = [.. remarks, missing];
        }
        return Spid(rule.Entry, rule.Form) with
        {
            Planned = planned, Real = real, Placed = placed.Matched, Records = records.Matched, State = state, Reason = reason, Remarks = remarks, Rule = index,
        };
    }

    /// <summary>Share of a line's NPCs that SPID leaves alone because another tool changed their outfit.</summary>
    private double KeptOut(int rule)
    {
        var targets = Simulator.Targets(rule).And(Population.HasOutfit);
        var weights = Weights(targets);
        double all = targets.Indices().Sum(i => weights[i]);
        return all <= 0 ? 0 : targets.And(Population.KeepsSpidOut).Indices().Sum(i => weights[i]) / all;
    }

    private string? MissingPieces(FormKey outfit)
    {
        if (!Setup.Layers.Missing.TryGetValue(outfit, out var missing)) return null;
        string which = string.Join(", ", missing.Take(3)) + (missing.Length > 3 ? "..." : "");
        return Setup.Layers.Outfits[outfit].Items.Length == 0
            ? $"none of the outfit's {missing.Length} pieces exist ({which})"
            : $"{missing.Length} of the outfit's {World.Outfits[outfit].Items.Length} pieces do not exist ({which})";
    }

    private (DistributionState, string) WhyNoNpc(int index)
    {
        var targets = Simulator.Targets(index);
        if (!targets.Any())
        {
            return _anyLevel.Value.Targets(index).Any()
                ? (DistributionState.OtherLevel, $"the NPCs it targets do not turn up at level {Population.PlayerLevel}")
                : (DistributionState.NoEffect, _anyLevel.Value.WhyNoTarget(index));
        }
        targets.And(Population.HasOutfit);
        return (DistributionState.NoEffect, targets.Any()
            ? "its armors have no model for the race of the NPCs it targets, so SPID refuses the outfit"
            : "the NPCs it targets have no default outfit, and SPID only replaces one");
    }

    private Distribution Spid(SpidEntry entry, FormKey outfit) => new()
    {
        Tool = "SPID", Mod = entry.Line.Mod, File = entry.Line.File, Number = entry.Line.Number, Text = entry.Line.Text, SpidLine = entry.Line,
        Outfit = outfit, OutfitName = outfit.IsNull ? entry.Form.Text : World.Describe(outfit), OutfitMod = ModOf(outfit), Declared = entry.Percent,
        SourceNumber = SourceNumber(entry.Line.File, entry.Line.Number), Change = ChangeOf(entry.Line), Added = OutputMod.IsOwn(entry.Line.File),
    };

    private EditedLine? ChangeOf(SpidLine line) =>
        _plan?.Files.FirstOrDefault(f => f.Changed.Count > 0 && f.Name == line.File)?.Changed.GetValueOrDefault(line.Number);

    /// <summary>The line's number in its mod's own file: each line changed above it added one, its original as a comment.</summary>
    private int SourceNumber(string file, int number) =>
        number - (_plan?.Files.FirstOrDefault(f => f.Name == file)?.Changed.Count(c => !c.Value.Off && c.Key <= number) ?? 0);

    /// <summary>The change that would give a SPID line another chance, or switch it off (null).</summary>
    public EditedLine Edit(Distribution line, double? percent) => line.Change is { } change
        ? change with { Percent = percent }
        : ChangeSet.For(Setup.SpidFiles.First(f => f.Name == line.File), line.SpidLine! with { Number = line.SourceNumber }, percent);

    /// <summary>Lines the user switched off: still listed, to switch them on again.</summary>
    private IEnumerable<Distribution> SwitchedOff()
    {
        foreach (var file in _plan?.Files.Where(f => f.CopiedFrom is not null) ?? [])
        {
            foreach (var (number, change) in file.Changed.Where(c => c.Value.Off))
            {
                var parsed = SpidParser.Parse(file.Name, file.CopiedFrom!, "", change.Text);
                if (parsed.Entries.FirstOrDefault() is not { } entry) continue;
                yield return Spid(entry, SpidRule.Resolve(entry, World).Form) with { Number = number, SourceNumber = SourceNumber(file.Name, number), Change = change, State = DistributionState.Off, Reason = "switched off in Outfitter" };
            }
        }
    }

    private string? ModOf(FormKey form) => form.IsNull ? null : World.ModOf(form.ModKey.FileName);

    private IEnumerable<Distribution> BrokenSpid()
    {
        foreach (var file in Files)
        {
            foreach (var entry in file.Entries.Where(e => e.Type == SpidType.Outfit))
            {
                var rule = SpidRule.Resolve(entry, World);
                if (rule.Broken is not { } why) continue;
                yield return Spid(entry, rule.Form) with { State = rule.MissingPlugin is null ? DistributionState.Broken : DistributionState.Optional, Reason = why, Remarks = rule.Remarks };
            }
            foreach (var rejected in file.Rejected)
            {
                yield return new Distribution
                {
                    Tool = "SPID", Mod = file.Mod, File = file.Name, Number = rejected.Line.Number, SourceNumber = SourceNumber(file.Name, rejected.Line.Number), Text = rejected.Line.Text, SpidLine = rejected.Line,
                    OutfitName = "", State = DistributionState.Broken, Reason = rejected.Reason,
                };
            }
        }
    }

    private IEnumerable<Distribution> SkyPatcher()
    {
        foreach (var line in Setup.Layers.SkyLines.Where(l => l.Category == SkyCategory.Npc && l["outfitdefault"] is not null))
        {
            string text = line["outfitdefault"]!;
            int pipe = text.IndexOf('|');
            FormKey outfit = default;
            if (pipe > 0 && uint.TryParse(text[(pipe + 1)..].Trim().Replace("0x", ""), System.Globalization.NumberStyles.HexNumber, null, out uint id)) outfit = World.KeyOf(text[..pipe].Trim(), id) ?? default;
            else if (World.Find(text) is { } named) outfit = named.Key;

            var state = DistributionState.Works;
            string reason = "";
            if (line.Matched == 0)
            {
                bool absent = line.Problems.Exists(p => p.Contains("not in the load order"));
                (state, reason) = (absent ? DistributionState.Optional : DistributionState.Broken, string.Join("; ", line.Problems));
            }
            else if (line.Overridden >= line.Matched)
            {
                (state, reason) = (DistributionState.NoEffect, "a later SkyPatcher line gives its NPCs another outfit");
            }
            yield return new Distribution
            {
                Tool = "SkyPatcher", Mod = line.Mod, File = line.File, Number = line.Number, SourceNumber = line.Number, Text = line.Text, SkyLine = line,
                Outfit = outfit, OutfitName = outfit.IsNull ? text : World.Describe(outfit), OutfitMod = ModOf(outfit),
                Records = line.Matched, Planned = line.Matched == 0 ? 0 : 100, Real = line.Matched == 0 ? 0 : 100.0 * (line.Matched - line.Overridden) / line.Matched, State = state, Reason = reason,
                Remarks = line.Matched > 0 ? line.Problems : [],
            };
        }
    }

    /// <summary>The lines that dress a SPID line's NPCs before it can, heaviest first.</summary>
    public IReadOnlyList<Blocker> BlockersOf(int rule)
    {
        var targets = Simulator.Targets(rule);
        var result = Simulator.Run(Weights(targets), targets);
        if (result.Total <= 0) return [];
        double kept = KeptOut(rule);
        IEnumerable<Blocker> tools = kept > 0 ? [new(null, kept * 100)] : [];
        return tools.Concat(Enumerable.Range(0, rule).Where(i => result.Rules[i].Won > 0)
            .Select(i => new Blocker(_byRule[i], result.Rules[i].Won / result.Total * 100)))
            .OrderByDescending(b => b.Percent).ToList();
    }

    /// <summary>
    /// What an extra line would meet, before every other mod's lines or after all of them.
    /// </summary>
    public Trial Try(SpidEntry entry, LinePlace place)
    {
        var rule = SpidRule.Resolve(entry, World);
        var targets = rule.Broken is null ? Simulator.TargetsOf(rule) : new BitSet(Population.Count);
        targets.And(Population.HasOutfit);
        if (Simulator.WrongRace(rule.Form) is { } wrong) targets.AndNot(wrong);
        var weights = Weights(targets);
        var kept = targets.Clone().And(Population.KeepsSpidOut);
        targets.AndNot(kept);
        double unreachable = kept.Indices().Sum(i => weights[i]);
        bool placed = ReferenceEquals(weights, Population.PlacedWeight);
        var result = Simulator.Run(weights, targets);
        if (result.Total <= 0) return new(0, unreachable, placed, 0);
        double taken = result.Rules.Where((_, i) => place == LinePlace.Last || _byRule[i].File == OutputMod.FirstFile).Sum(r => r.Won);
        return new(result.Total, unreachable, placed, Math.Max(0, 1 - taken / result.Total));
    }

    /// <summary>Placed counts, or one per record for a set of NPCs of which none is placed.</summary>
    private double[] Weights(BitSet set) => set.Indices().Any(i => Population.PlacedWeight[i] > 0) ? Population.PlacedWeight : Population.RecordWeight;
}
