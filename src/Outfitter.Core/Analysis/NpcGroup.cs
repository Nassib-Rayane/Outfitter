using Outfitter.Core.Simulation;
using Outfitter.Core.World;

namespace Outfitter.Core.Analysis;

/// <summary>A kind of NPC people think in ("Bandits"), as the forms and names that define it.</summary>
/// <param name="Forms">EditorIDs of factions, races or classes: the NPC must have one of them, when given.</param>
/// <param name="Names">Keywords or exact names: the NPC must have one of them, when given.</param>
/// <param name="NameParts">The name, EditorID or a keyword must contain one of these, when given.</param>
public sealed record NpcGroup(string Name, string[] Forms, string[]? Names = null, string[]? NameParts = null)
{
    public static readonly IReadOnlyList<NpcGroup> Known =
    [
        new("Bandits", ["BanditFaction"]),
        new("Bandit chiefs", ["BanditFaction"], NameParts: ["Chief", "Boss"]),
        new("Vampires", [], ["Vampire"]),
        new("Necromancers", ["NecromancerFaction"]),
        new("Warlocks and mages", ["WarlockFaction"]),
        new("Forsworn", ["ForswornFaction"]),
        new("Guards", ["GuardDialogueFaction", "isGuardFaction"]),
        new("Imperial soldiers", ["CWImperialFaction", "CWImperialFactionNPC"]),
        new("Stormcloaks", ["CWSonsFaction", "CWSonsFactionNPC"]),
        new("Thalmor", ["ThalmorFaction"]),
        new("Silver Hand", ["SilverHandFaction"]),
        new("Dawnguard", ["DLC1DawnguardFaction"]),
        new("Vigilants of Stendarr", ["VigilantOfStendarrFaction"]),
        new("Hunters", ["HunterFaction"]),
        new("Companions", ["CompanionsFaction"]),
        new("College of Winterhold", ["CollegeofWinterholdFaction"]),
        new("Thieves Guild", ["ThievesGuildFaction"]),
        new("Dark Brotherhood", ["DarkBrotherhoodFaction"]),
        new("Jarls", ["JobJarlFaction"]),
        new("Court wizards", ["JobCourtWizardFaction"]),
        new("Merchants", ["JobMerchantFaction"]),
        new("Innkeepers and servers", ["JobInnkeeperFaction", "JobInnServer"]),
        new("Blacksmiths", ["JobBlacksmithFaction"]),
        new("Priests", ["JobPriestFaction"]),
        new("Bards", ["JobBardFaction"]),
        new("Farmers", ["JobFarmerFaction"]),
        new("Miners", ["JobMinerFaction"]),
        new("Beggars", ["FavorJobsBeggarsFaction"]),
        new("Possible followers", ["PotentialFollowerFaction"]),
        new("Everyone", [], ["ActorTypeNPC"]),
    ];

    public BitSet Members(OutfitAnalysis analysis)
    {
        // The same tests as the SPID line written for the group, so both mean the same NPCs.
        var population = analysis.Population;
        var world = analysis.Setup.World;
        var members = new BitSet(population.Count, full: true);
        if (Forms.Length > 0) members.And(Any(Forms.Select(f => world.Find(f) is { } form ? population.Having(form.Key) : null)));
        if (Names is { } names) members.And(Any(names.Select(population.Named)));
        if (NameParts is { } parts) members.And(Any(parts.Select(population.Containing)));
        return members;

        BitSet Any(IEnumerable<BitSet?> sets) => sets.Aggregate(new BitSet(population.Count), (all, set) => set is null ? all : all.Or(set));
    }

    /// <summary>A group for whatever the user types: a faction, race, class, keyword, name or part of one.</summary>
    public static NpcGroup? FromText(string text, OutfitAnalysis analysis)
    {
        text = text.Trim();
        if (text.Length == 0) return null;
        if (analysis.Setup.World.Find(text) is { Kind: not (FormKind.Keyword or FormKind.Npc) }) return new(text, [text]);
        if (analysis.Population.Named(text).Any()) return new(text, [], [text]);
        return new($"*{text}*", [], ["ActorTypeNPC"], [text]);
    }
}
