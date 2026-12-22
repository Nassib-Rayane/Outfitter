using Mutagen.Bethesda.Plugins;
using TemplateFlag = Mutagen.Bethesda.Skyrim.NpcConfiguration.TemplateFlag;

namespace Outfitter.Core.World;

/// <summary>
/// Copies into NPC records what they take from a template that is a single NPC, as the game does while
/// it loads. From then on each record goes its own way: what a tool changes on the template no longer
/// reaches those built on it. Only templates that are leveled lists are still followed in play.
/// </summary>
public static class Templates
{
    private const int MaxDepth = 16;

    public static Dictionary<FormKey, NpcRecord> Copy(IReadOnlyDictionary<FormKey, NpcRecord> npcs)
    {
        var done = new Dictionary<FormKey, NpcRecord>(npcs.Count);
        foreach (var npc in npcs.Values) Of(npc, 0);
        return done;

        NpcRecord Of(NpcRecord npc, int depth)
        {
            if (done.TryGetValue(npc.Key, out var known)) return known;
            if (depth < MaxDepth && npc.TemplateFlags != 0 && npcs.TryGetValue(npc.Template, out var template)) npc = Take(npc, Of(template, depth + 1));
            return done[npc.Key] = npc;
        }
    }

    private static NpcRecord Take(NpcRecord npc, NpcRecord from)
    {
        if (Takes(TemplateFlag.Traits)) npc = npc with { Race = from.Race, Female = from.Female, Voice = from.Voice, Skin = from.Skin, Weight = from.Weight, SkinTone = from.SkinTone, FaceOf = from.FaceOf };
        if (Takes(TemplateFlag.Stats))
            npc = npc with { Level = from.Level, LevelMult = from.LevelMult, MinLevel = from.MinLevel, MaxLevel = from.MaxLevel, Class = from.Class, AutoSkills = from.AutoSkills, Skills = from.Skills };
        if (Takes(TemplateFlag.Factions)) npc = npc with { Factions = from.Factions, DormantFactions = from.DormantFactions };
        if (Takes(TemplateFlag.SpellList)) npc = npc with { Spells = from.Spells, Perks = from.Perks };
        if (Takes(TemplateFlag.AIData)) npc = npc with { CombatStyle = from.CombatStyle };
        if (Takes(TemplateFlag.BaseData)) npc = npc with { Name = from.Name, Unique = from.Unique, Summonable = from.Summonable };
        if (Takes(TemplateFlag.Inventory)) npc = npc with { Outfit = from.Outfit, SleepOutfit = from.SleepOutfit, OutfitHistory = from.OutfitHistory, OutfitFrom = from.OutfitFrom ?? from.ToString() };
        if (Takes(TemplateFlag.Keywords)) npc = npc with { Keywords = from.Keywords };
        // What the template itself takes from a leveled list is only known once an actor appears.
        return npc with { TemplateFlags = npc.TemplateFlags & from.TemplateFlags };

        bool Takes(TemplateFlag flag) => npc.TemplateFlags.HasFlag(flag) && !from.TemplateFlags.HasFlag(flag);
    }
}
