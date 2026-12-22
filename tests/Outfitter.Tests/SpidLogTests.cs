using Mutagen.Bethesda.Plugins;
using Outfitter.Core.InGame;

namespace Outfitter.Tests;

public class SpidLogTests
{
    private static FormKey? KeyOf(uint id) => id >> 24 == 0xFF ? null : new FormKey(ModKey.FromFileName("Skyrim.esm"), id & 0xFFFFFF);

    [Fact]
    public void Reads_what_each_actor_was_given()
    {
        var decisions = SpidLog.Parse(
        [
            "[12:40:38:000] [📦] Distribution for HuldaRef [ACHR:0001336B] (Base: Hulda \"Hulda\" [NPC_:00013BA3])",
            "[12:40:38:000] [📦] \tKYWD",
            "[12:40:38:000] [📦] \t\tSomeKeyword [KYWD:FF0035C2] @ A_DISTR.ini",
            "[12:40:38:000] [📦] \tOTFT",
            "[12:40:38:000] [📦] \t\tFineClothesOutfit01 [OTFT:0009D5E0] @ !Outfitter_DISTR.ini",
            "[12:40:38:001] [📦] Distribution for [ACHR:FF000D31] (Base: \"Bandit Archer\" [NPC_:FF00421A])",
            "[12:40:38:001] [📦] \tKYWD",
            "[12:40:38:001] [📦] \t\tSomeKeyword [KYWD:FF0035C2] @ A_DISTR.ini",
            "[12:40:38:002] [💀][📦] Distribution for [ACHR:0001336C] (Base: \"Dead Bandit\" [NPC_:FF00421B])",
            "[12:40:38:002] [💀][📦] \tOTFT",
            "[12:40:38:002] [💀][📦] \t\tFineClothesOutfit01 [OTFT:0009D5E0] @ B_DISTR.ini",
        ], KeyOf);
        Assert.Equal(["01336B:Skyrim.esm", "FF000D31"], decisions.Keys);
        Assert.Equal(("9D5E0", "!Outfitter_DISTR.ini"), (decisions["01336B:Skyrim.esm"].Outfit!.Value.ID.ToString("X"), decisions["01336B:Skyrim.esm"].File));
        Assert.Null(decisions["FF000D31"].Outfit);
    }

    [Fact]
    public void Does_not_credit_an_actor_with_an_outfit_given_to_nobody_named()
    {
        // The Bannered Mare on 2026-12-22: the outfit is the innkeeper's, whose name SPID left out.
        var decisions = SpidLog.Parse(
        [
            "[13:33:56:425] [📦] Distribution for [ACHR:0001336C] (Base: Eldawyn3DNPC \"Eldawyn\" [NPC_:0001336D])",
            "[13:33:56:426] [📦] \tKYWD",
            "[13:33:56:426] [📦] \t\tSomeKeyword [KYWD:FF0035C2] @ A_DISTR.ini",
            "[13:33:56:465] [📦] \tOTFT",
            "[13:33:56:465] [📦] \t\tFineClothesOutfit01 [OTFT:0009D5E0] @ !Outfitter_DISTR.ini",
        ], KeyOf);
        Assert.Null(Assert.Single(decisions).Value.Outfit);
    }
}
