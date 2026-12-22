using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace Outfitter.Core.World;

public enum FormKind
{
    Other, Npc, Outfit, Keyword, Faction, Class, Race, CombatStyle, VoiceType, Spell, Perk, Armor, Location, FormList, LeveledItem, LeveledNpc,
}

/// <summary>What Outfitter keeps of any record a config can name.</summary>
public sealed record FormInfo(FormKey Key, FormKind Kind, string? EditorId, string? Name);

/// <summary>A value a plugin gave a record, for the "who set this" trace.</summary>
public sealed record PluginValue(string Plugin, FormKey Value);

/// <summary>The winning version of an NPC record, detached from the plugin files.</summary>
public sealed record NpcRecord
{
    public required FormKey Key { get; init; }
    public required string Plugin { get; init; }
    public string? EditorId { get; init; }
    public string? Name { get; init; }
    public FormKey Template { get; init; }

    /// <summary>What the NPC takes from its template; once <see cref="Templates"/> is through, only what a leveled list decides.</summary>
    public NpcConfiguration.TemplateFlag TemplateFlags { get; init; }

    /// <summary>The NPC its outfit was copied from as the game loaded.</summary>
    public string? OutfitFrom { get; init; }

    public bool Female { get; init; }
    public bool Unique { get; init; }
    public bool Summonable { get; init; }
    public bool IsPreset { get; init; }

    /// <summary>Whether the game works out the skills from race, class and level instead of reading <see cref="Skills"/>.</summary>
    public bool AutoSkills { get; init; }

    /// <summary>Fixed level, or 0 when <see cref="LevelMult"/> follows the player's.</summary>
    public int Level { get; init; }
    public float LevelMult { get; init; }
    public int MinLevel { get; init; }
    public int MaxLevel { get; init; }

    public FormKey Race { get; init; }
    public FormKey Class { get; init; }
    public FormKey CombatStyle { get; init; }
    public FormKey Voice { get; init; }
    public FormKey Skin { get; init; }

    /// <summary>The NPC whose face it has, when that comes from a template; the game keeps one face file per NPC.</summary>
    public FormKey FaceOf { get => field.IsNull ? Key : field; init; }

    /// <summary>Build, from 0 (thin) to 100.</summary>
    public float Weight { get; init; } = 100;

    /// <summary>Skin tone, as 0xRRGGBB; null when the record has none.</summary>
    public int? SkinTone { get; init; }
    public FormKey Outfit { get; init; }
    public FormKey SleepOutfit { get; init; }
    public FormKey[] Factions { get; init; } = [];

    /// <summary>Factions listed with a negative rank: the NPC is no member for the game nor for SPID, but SkyPatcher's filters count them.</summary>
    public FormKey[] DormantFactions { get; init; } = [];
    public FormKey[] Keywords { get; init; } = [];
    public FormKey[] Spells { get; init; } = [];
    public FormKey[] Perks { get; init; } = [];
    public byte[] Skills { get; init; } = [];

    /// <summary>Level the skills stay worked out for, when something changed the NPC's level after the game had loaded it.</summary>
    public int? SkillLevel { get; init; }

    /// <summary>Default outfits set by each plugin that has the record, load order first.</summary>
    public IReadOnlyList<PluginValue> OutfitHistory { get; init; } = [];

    public int LevelFor(int playerLevel)
    {
        if (LevelMult <= 0) return Math.Max(1, Level);
        int level = Math.Max(1, (int)(playerLevel * LevelMult));
        if (MinLevel > 0) level = Math.Max(level, MinLevel);
        if (MaxLevel > 0) level = Math.Min(level, MaxLevel);
        return level;
    }

    /// <summary>
    /// Skills at a level. Worked out ones start at 15 plus what the race gives; each level after
    /// the first adds 8 points, spread as the class weighs the skills.
    /// </summary>
    public byte[] SkillsAt(int level, RaceRecord? race, byte[]? classWeights)
    {
        if (!AutoSkills) return Skills;
        level = SkillLevel ?? level;
        var result = new byte[18];
        int total = classWeights?.Sum(w => w) ?? 0;
        for (int i = 0; i < result.Length; i++)
        {
            double gained = total > 0 ? 8.0 * (level - 1) * classWeights![i] / total : 0;
            result[i] = (byte)Math.Min(100, 15 + (race?.SkillBoosts.ElementAtOrDefault(i) ?? 0) + (int)Math.Round(gained, MidpointRounding.AwayFromZero));
        }
        return result;
    }

    // Records are looked up by reference; comparing every field would be slow and useless.
    public bool Equals(NpcRecord? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => Key.GetHashCode();

    public override string ToString() => Name is { Length: > 0 } ? $"{Name} [{EditorId}]" : EditorId ?? Key.ToString();
}

public sealed record RaceRecord(FormKey Key, string? EditorId, string? Name, FormKey[] Keywords, bool Child, FormKey ArmorRace)
{
    /// <summary>What the race adds to each of the 18 skills.</summary>
    public sbyte[] SkillBoosts { get; init; } = [];

    /// <summary>Path of the male skeleton.</summary>
    public string? Skeleton { get; init; }
    public string? FemaleSkeleton { get; init; }

    /// <summary>The armor that stands for the bare body.</summary>
    public FormKey Skin { get; init; }
}

/// <summary>A texture set put in place of the one of a mesh's shape.</summary>
public sealed record TextureSwap(string Shape, int Index, FormKey TextureSet);

/// <summary>What an armor addon shows on one sex.</summary>
/// <param name="Priority">Which addon shows when two cover the same part of the body.</param>
/// <param name="Weighted">Whether the mesh comes as a thin and a heavy version, _0 and _1.</param>
/// <param name="SkinTextures">For bare bodies: the skin also put on the body parts armor meshes show.</param>
public sealed record AddonModel(string? Mesh, TextureSwap[] Swaps, int Priority, bool Weighted, FormKey SkinTextures);

/// <summary>The part of an armor made for some races: the meshes, and the parts of the body they cover.</summary>
public sealed record AddonRecord(FormKey Key, string? EditorId, FormKey[] Races, uint Slots, AddonModel Female, AddonModel Male);

public sealed record OutfitRecord(FormKey Key, string? EditorId, string Plugin, FormKey[] Items);

public sealed record ListEntry(FormKey Form, int Level, int Count);

/// <summary>A leveled NPC or item list.</summary>
public sealed record LeveledList(FormKey Key, string? EditorId, int ChanceNone, bool AllBelow, bool UseAll, ListEntry[] Entries);

/// <summary>An armor: the races some of its addons fit.</summary>
public sealed record ArmorRecord(FormKey Key, string? EditorId, string? Name, string Plugin, FormKey[] Addons, uint Slots);
