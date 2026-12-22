using Mutagen.Bethesda.Plugins;
using Outfitter.Core;
using Outfitter.Core.Layers;
using Outfitter.Core.World;
using TemplateFlag = Mutagen.Bethesda.Skyrim.NpcConfiguration.TemplateFlag;

namespace Outfitter.View3D;

/// <summary>Someone to show an outfit on.</summary>
/// <param name="Body">The record that gives the race, the sex, the build and the face.</param>
/// <param name="Pick">EditorID of the NPC the game picks, for one built on leveled lists.</param>
public sealed record Wearer(NpcRecord Body, string Name, string? Pick = null)
{
    public override string ToString() => Pick is null || Pick == Name ? Name : $"{Name} [{Pick}]";
}

/// <summary>Who shows an outfit.</summary>
public static class Wearers
{
    // Plain, unique Nords everyone knows.
    private static readonly string[] Women = ["Ysolda", "Carlotta", "Lydia", "HousecarlWhiterun"], Men = ["Mikael", "Nazeem", "Brenuin"];

    /// <summary>When no NPC in particular is asked for.</summary>
    public static NpcRecord? Default(Setup setup, bool female) =>
        (female ? Women : Men).Select(n => setup.World.Find(n) is { } form ? setup.Layers.Npcs.GetValueOrDefault(form.Key) : null).FirstOrDefault(n => n is not null && n.Female == female)
        ?? setup.Layers.Npcs.Values.FirstOrDefault(n => n.Unique && n.Female == female);

    /// <summary>
    /// The bodies an NPC can have, the likeliest first. One built on leveled lists has none of its own:
    /// its record often says fox, the first race of all, and the game takes the body of the NPC it picks.
    /// </summary>
    /// <param name="among">The only ways it turns up that count, when some do not get the outfit.</param>
    /// <returns>Nothing when its lists lead to no one.</returns>
    public static IReadOnlyList<Wearer> Of(LayeredWorld layers, NpcRecord npc, FormKey outfit, int level, IEnumerable<NpcVariant>? among = null)
    {
        if (!IsOpen(npc)) return [new(npc, Called(npc.Name, npc))];
        var found = Known(among ?? []);
        if (found.Count == 0) found = Known(new VariantBuilder(layers.Npcs, layers.World.NpcLists, level).Of(npc));
        if (found.Count == 0) found = Known(new VariantBuilder(layers.Npcs, layers.World.NpcLists, null).Of(npc));
        Prefer(v => v.Inventory.Outfit == outfit);
        Prefer(v => layers.CanWear(outfit, v.Traits.Race));
        Prefer(v => Dresser.IsAdult(layers.Races.GetValueOrDefault(v.Traits.Race)));
        return [.. found.GroupBy(v => v.Traits.Key).OrderByDescending(g => g.Sum(v => v.Weight)).Select(g => g.MaxBy(v => v.Weight)!)
            .Select(v => v.Leveled ? new Wearer(v.Traits, Called(v.Name, v.Picks[0]), v.Picks[0].EditorId) : new Wearer(v.Traits, Called(v.Name, v.Traits)))];

        void Prefer(Predicate<NpcVariant> good)
        {
            if (found.FindAll(good) is { Count: > 0 } better) found = better;
        }

        List<NpcVariant> Known(IEnumerable<NpcVariant> variants) => [.. variants.Where(v => !IsOpen(v.Traits))];

        // Whether its body is still to be picked.
        bool IsOpen(NpcRecord record) => record.TemplateFlags.HasFlag(TemplateFlag.Traits) && (layers.World.NpcLists.ContainsKey(record.Template) || layers.Npcs.ContainsKey(record.Template));

        static string Called(string? name, NpcRecord record) => name is { Length: > 0 } ? name : record.EditorId ?? record.Key.ToString();
    }
}
