using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Editing;
using Outfitter.Core.Simulation;
using Outfitter.Core.Spid;
using Outfitter.Core.World;

namespace Outfitter.Tests;

public class SimulatorTests
{
    private readonly TestWorld _w = new();

    private static double Won(SpidSimulator s, int rule) => s.Run(s.Population.RecordWeight).Rules[rule].Won;

    [Fact]
    public void First_line_to_pass_wins()
    {
        _w.Npc("Bandit", faction: "BanditFaction");
        var s = _w.Simulate("Outfit = OutfitA|NONE|BanditFaction|NONE|NONE|NONE|20", "Outfit = OutfitB|NONE|BanditFaction|NONE|NONE|NONE|50", "Outfit = OutfitC|NONE|BanditFaction", "Outfit = OutfitD|NONE|BanditFaction");
        var result = s.Run(s.Population.RecordWeight);
        Assert.Equal([0.2, 0.4, 0.4, 0.0], result.Rules.Select(r => Math.Round(r.Won, 9)));
        Assert.Equal(0, result.KeptDefault, 9);
        Assert.Equal(0.5, result.Rules[1].PlannedChance * 1.25, 9);  // 0.5 of the 80 % its own mod's first line leaves
    }

    [Fact]
    public void A_line_is_planned_as_if_its_mod_were_alone()
    {
        _w.Npc("Bandit", faction: "BanditFaction");
        var s = _w.Simulate(("ModA", "Outfit = OutfitA|NONE|BanditFaction|NONE|NONE|NONE|90"), ("ModB", "Outfit = OutfitB|NONE|BanditFaction|NONE|NONE|NONE|50"));
        var share = s.Run(s.Population.RecordWeight).Rules[1];
        Assert.Equal(0.5, share.PlannedChance, 9);
        Assert.Equal(0.05, share.RealChance, 9);
    }

    [Fact]
    public void Npcs_without_an_outfit_or_of_a_race_without_model_get_none()
    {
        _w.Npc("Naked", faction: "BanditFaction", outfit: null);
        _w.Npc("Orc", faction: "BanditFaction", race: "OrcRace");
        _w.Npc("Nord", faction: "BanditFaction");
        var s = _w.Simulate("Outfit = NordOnly|NONE|BanditFaction");
        Assert.Equal(1, Won(s, 0), 9);
        Assert.Equal(3, s.Targets(0).Count());
    }

    [Fact]
    public void Keywords_are_handed_out_before_the_lines_that_need_them()
    {
        _w.Npc("Nazeem");
        _w.Npc("Lydia");
        var s = _w.Simulate("Keyword = Later|First", "Keyword = First|Nazeem", "Outfit = OutfitA|Later");
        Assert.Equal(1, Won(s, 0), 9);
    }

    [Fact]
    public void Circular_keywords_only_lose_the_link_that_closes_the_circle()
    {
        var order = SpidSimulator.KeywordOrder([("A", Filters("B")), ("B", Filters("A")), ("C", Filters("A"))], new HashSet<string>());
        Assert.Equal(["B", "A", "C"], order);

        static StringFilters Filters(params string[] match) => new([], [], match, []);
    }

    [Fact]
    public void Keywords_with_wildcards_wait_for_those_that_name_fewer()
    {
        // As in SPID's log: MAGECORE_isMage (*Mage, *Wizard...) comes after the keywords that name none.
        _w.Npc("Shaman", faction: "BanditFaction");
        var s = _w.Simulate("Keyword = isMage|*Wizard", "Keyword = ClassWizard|NONE|BanditFaction", "Outfit = OutfitA|isMage");
        Assert.Equal(1, Won(s, 0), 9);
        Assert.Equal(["Plain", "Wild"], SpidSimulator.KeywordOrder([("Wild", new([], [], [], ["Damage"])), ("Plain", new([], [], [], []))], new HashSet<string> { "MagicDamageFire" }));
        Assert.Equal(["Wild", "Plain"], SpidSimulator.KeywordOrder([("Wild", new([], [], [], ["Nothing"])), ("Plain", new([], [], [], []))], new HashSet<string> { "MagicDamageFire" }));
    }

    [Fact]
    public void Shared_random_keywords_match_actual_draws()
    {
        for (int i = 0; i < 400; i++) _w.Npc($"Guard{i}", faction: "GuardFaction");
        // Both outfits hinge on the same draw, so treating them as independent would be wrong.
        var s = _w.Simulate("Keyword = Lucky|NONE|GuardFaction|NONE|NONE|NONE|30", "Outfit = OutfitA|Lucky|NONE|NONE|NONE|NONE|50", "Outfit = OutfitB|Lucky", "Outfit = OutfitC|-Lucky|GuardFaction");
        var rules = s.Run(s.Population.RecordWeight).Rules;
        Assert.InRange(rules[0].Won / 400, 0.14, 0.16);
        Assert.InRange(rules[1].Won / 400, 0.14, 0.16);
        Assert.InRange(rules[2].Won / 400, 0.68, 0.72);
        Assert.Equal(400, rules.Sum(r => r.Won), 6);

        var random = new Random(1);
        int[] drawn = new int[3];
        for (int i = 0; i < 100_000; i++)
        {
            bool lucky = random.NextDouble() < 0.3;
            drawn[!lucky ? 2 : random.NextDouble() < 0.5 ? 0 : 1]++;
        }
        for (int r = 0; r < 3; r++) Assert.InRange(rules[r].Won / 400 - drawn[r] / 100_000.0, -0.02, 0.02);
    }

    [Fact]
    public void Exclusive_groups_leave_one_keyword()
    {
        _w.Npc("Nazeem");
        var s = _w.Simulate("ExclusiveGroup = Skill|Master,Expert", "Keyword = Master|Nazeem", "Keyword = Expert|Nazeem", "Outfit = OutfitA|Expert", "Outfit = OutfitB|Master");
        Assert.Equal(0, Won(s, 0), 9);
        Assert.Equal(1, Won(s, 1), 9);
    }

    [Fact]
    public void Leveled_npcs_split_among_what_their_list_gives_at_the_player_level()
    {
        _w.Npc("EncBandit01", name: "Bandit", level: 1);
        _w.Npc("EncBandit02", name: "Bandit Outlaw", level: 5);
        _w.Npc("EncBandit03", name: "Bandit Chief", level: 5);
        _w.List("LCharBandit", (1, "EncBandit01"), (5, "EncBandit02"), (5, "EncBandit03"));
        var placed = _w.Npc("LvlBandit", name: "", template: "LCharBandit");
        var s = _w.Simulate(10, "Outfit = OutfitA|Bandit Outlaw", "Outfit = OutfitB|LvlBandit+Bandit Chief", "Outfit = OutfitC|LvlBandit+Bandit");
        var result = s.Run(s.Population.RecordWeight, s.Population.OfRoot(placed));
        Assert.Equal([0.5, 0.5, 0], result.Rules.Select(r => Math.Round(r.Won, 9)));
    }

    [Fact]
    public void Npcs_whose_outfit_SkyPatcher_changed_never_get_one_from_spid()
    {
        var hulda = _w.Npc("Hulda");
        _w.Npc("Saadia");
        _w.SkyPatcher($"filterByNpcs=Skyrim.esm|{hulda.ID:X}:outfitDefault=Skyrim.esm|{_w.Key("OutfitB").ID:X}");
        var s = _w.Simulate("Outfit = OutfitA|Hulda", "Outfit = OutfitA|Saadia");
        Assert.Equal(_w.Key("OutfitB"), s.Population.Variants.Single(v => v.Root.Key == hulda).Inventory.Outfit);
        Assert.Equal(0, Won(s, 0), 9);
        Assert.Equal(1, Won(s, 1), 9);
    }

    [Fact]
    public void An_NPC_built_on_another_copies_it_before_SkyPatcher_changes_either()
    {
        var iona = _w.Npc("Iona", outfit: "OutfitA", level: 10);
        var early = _w.Npc("IonaEarly", outfit: "Default", level: 1, template: "Iona");
        _w.SkyPatcher($"filterByNpcs=Skyrim.esm|{iona.ID:X}:outfitDefault=Skyrim.esm|{_w.Key("OutfitB").ID:X}");
        var s = _w.Simulate("Outfit = OutfitC|NONE|NONE|10");
        NpcVariant Of(FormKey npc) => s.Population.Variants.Single(v => v.Root.Key == npc);
        Assert.Equal((_w.Key("OutfitB"), _w.Key("OutfitA")), (Of(iona).Inventory.Outfit, Of(early).Inventory.Outfit));
        Assert.Equal(1, Won(s, 0), 9);  // IonaEarly is of level 10 too; SkyPatcher keeps SPID away from Iona alone
    }

    [Fact]
    public void SaysWhenALineDependsOnALocation()
    {
        _w.Npc("Gerdur");
        var s = _w.Simulate("Outfit = OutfitA|NONE|RiverwoodLocation", "Outfit = OutfitB|Gerdur");
        Assert.Contains("RiverwoodLocation", Assert.Single(s.OutfitRules[0].Remarks));
        Assert.Empty(s.OutfitRules[1].Remarks);
    }

    [Fact]
    public void TargetsOneNpcByFormIdWhenOthersShareItsName()
    {
        var mikael = _w.Npc("Mikael", "Mikael");
        var other = _w.Npc("OtherMikael", "Mikael");
        var lydia = _w.Npc("HousecarlWhiterun", "Lydia");
        var population = _w.Simulate("Outfit = OutfitA|Mikael").Population;
        Target Of(FormKey npc) => Target.Of(population.Variants.Single(v => v.Root.Key == npc).Root, population);
        Assert.Equal(("", $"0x{mikael.ID:X}~Skyrim.esm"), (Of(mikael).Strings, Of(mikael).Forms));
        Assert.Equal(("OtherMikael", ""), (Of(other).Strings, Of(other).Forms));
        Assert.Equal(("HousecarlWhiterun", ""), (Of(lydia).Strings, Of(lydia).Forms));
    }
}
