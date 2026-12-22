using System.Collections.Concurrent;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using Stt.Vfs;

namespace Outfitter.Core.World;

/// <summary>A plugin of the load order and the MO2 mod it comes from.</summary>
internal sealed record PluginSlot(string Name, string Mod, bool IsLight);

/// <summary>
/// The records that decide what NPCs wear, as the load order leaves them: NPCs, outfits, leveled
/// lists, armors, and the names of everything a config can refer to.
/// </summary>
public sealed class GameWorld
{
    private readonly Dictionary<string, FormInfo> _byEditorId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PluginSlot> _plugins;
    private readonly Dictionary<int, string> _fullSlots = [];
    private readonly Dictionary<int, string> _lightSlots = [];

    public required IReadOnlyDictionary<FormKey, NpcRecord> Npcs { get; init; }
    public required IReadOnlyDictionary<FormKey, OutfitRecord> Outfits { get; init; }
    public required IReadOnlyDictionary<FormKey, RaceRecord> Races { get; init; }
    public required IReadOnlyDictionary<FormKey, LeveledList> NpcLists { get; init; }
    public required IReadOnlyDictionary<FormKey, LeveledList> ItemLists { get; init; }
    public required IReadOnlyDictionary<FormKey, ArmorRecord> Armors { get; init; }
    public required IReadOnlyDictionary<FormKey, FormKey[]> AddonRaces { get; init; }
    public required IReadOnlyDictionary<FormKey, FormKey[]> FormLists { get; init; }

    /// <summary>What armors look like; only the 3D view needs it.</summary>
    public IReadOnlyDictionary<FormKey, AddonRecord> Addons { get; init; } = new Dictionary<FormKey, AddonRecord>();

    /// <summary>The textures of each texture set, in the order of the record: TX00 to TX07.</summary>
    public IReadOnlyDictionary<FormKey, string?[]> TextureSets { get; init; } = new Dictionary<FormKey, string?[]>();

    /// <summary>How much each class weighs the 18 skills.</summary>
    public IReadOnlyDictionary<FormKey, byte[]> ClassSkills { get; init; } = new Dictionary<FormKey, byte[]>();
    public required IReadOnlyDictionary<FormKey, FormInfo> Forms { get; init; }

    /// <summary>Plugins that could not be read (entirely), with the reason.</summary>
    public required IReadOnlyList<(string Plugin, string Error)> Failures { get; init; }

    private GameWorld(IEnumerable<PluginSlot> plugins)
    {
        _plugins = new(StringComparer.OrdinalIgnoreCase);
        int full = 0, light = 0;
        foreach (var plugin in plugins)
        {
            _plugins[plugin.Name] = plugin;
            if (plugin.IsLight) _lightSlots[light++] = plugin.Name;
            else _fullSlots[full++] = plugin.Name;
        }
    }

    /// <summary>A world made of the given records, for tests.</summary>
    internal static GameWorld FromRecords(IEnumerable<string> plugins, IEnumerable<FormInfo> forms, IReadOnlyDictionary<FormKey, NpcRecord> npcs,
        IReadOnlyDictionary<FormKey, OutfitRecord> outfits, IReadOnlyDictionary<FormKey, RaceRecord> races, IReadOnlyDictionary<FormKey, LeveledList> npcLists,
        IReadOnlyDictionary<FormKey, ArmorRecord> armors, IReadOnlyDictionary<FormKey, FormKey[]> addonRaces)
    {
        var known = forms.ToDictionary(f => f.Key);
        var world = new GameWorld(plugins.Select(p => new PluginSlot(p, "Test", false)))
        {
            Npcs = npcs, Outfits = outfits, Races = races, NpcLists = npcLists, ItemLists = new Dictionary<FormKey, LeveledList>(), Armors = armors,
            AddonRaces = addonRaces, FormLists = new Dictionary<FormKey, FormKey[]>(), Forms = known, Failures = [],
        };
        foreach (var form in known.Values)
            if (form.EditorId is { } id) world._byEditorId[id] = form;
        return world;
    }

    public bool HasPlugin(string name) => _plugins.ContainsKey(name);

    /// <summary>The MO2 mod whose copy of the plugin the game loads.</summary>
    public string? ModOf(string plugin) => _plugins.GetValueOrDefault(plugin)?.Mod;

    public FormInfo? Find(FormKey key) => Forms.GetValueOrDefault(key);

    public FormInfo? Find(string editorId) => _byEditorId.GetValueOrDefault(editorId);

    /// <summary>
    /// A FormID next to its plugin's name. The load order bytes authors leave in it are dropped,
    /// as the game's own lookup does.
    /// </summary>
    public FormKey? KeyOf(string plugin, uint id)
    {
        if (!_plugins.TryGetValue(plugin, out var found)) return null;
        return new FormKey(ModKey.FromFileName(found.Name), found.IsLight ? id & 0xFFF : id & 0xFFFFFF);
    }

    /// <summary>A FormID as the game numbers it at run time (first byte = load order).</summary>
    public FormKey? KeyOfRuntime(uint id)
    {
        int slot = (int)(id >> 24);
        if (slot == 0xFE) return _lightSlots.TryGetValue((int)(id >> 12) & 0xFFF, out var light) ? new FormKey(ModKey.FromFileName(light), id & 0xFFF) : null;
        return _fullSlots.TryGetValue(slot, out var full) ? new FormKey(ModKey.FromFileName(full), id & 0xFFFFFF) : null;
    }

    public string Describe(FormKey key)
    {
        if (key.IsNull) return "(none)";
        return Find(key) is { } form ? (form.EditorId ?? form.Name ?? key.ToString()) : key.ToString();
    }

    private sealed class PluginPart
    {
        public readonly List<(NpcRecord Npc, FormKey Outfit)> Npcs = [];
        public readonly List<OutfitRecord> Outfits = [];
        public readonly List<RaceRecord> Races = [];
        public readonly List<LeveledList> NpcLists = [];
        public readonly List<LeveledList> ItemLists = [];
        public readonly List<ArmorRecord> Armors = [];
        public readonly List<AddonRecord> Addons = [];
        public readonly List<(FormKey Key, string?[] Textures)> TextureSets = [];
        public readonly List<(FormKey Key, FormKey[] Items)> FormLists = [];
        public readonly List<(FormKey Key, byte[] SkillWeights)> Classes = [];
        public readonly List<FormInfo> Forms = [];
        public string? Error;
    }

    public static GameWorld Load(GameLoadOrder loadOrder)
    {
        var parts = new PluginPart[loadOrder.Plugins.Count];
        Parallel.For(0, parts.Length, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 2, 2, 12) },
            i => parts[i] = Read(loadOrder.Plugins[i]));

        // Later plugins win, except for EditorIDs: powerofthree's Tweaks, which SPID gets them from,
        // keeps the first name an NPC was loaded with, and the first form a name was given to.
        var npcs = new Dictionary<FormKey, NpcRecord>();
        var history = new Dictionary<FormKey, List<PluginValue>>();
        var outfits = new Dictionary<FormKey, OutfitRecord>();
        var races = new Dictionary<FormKey, RaceRecord>();
        var npcLists = new Dictionary<FormKey, LeveledList>();
        var itemLists = new Dictionary<FormKey, LeveledList>();
        var armors = new Dictionary<FormKey, ArmorRecord>();
        var addons = new Dictionary<FormKey, AddonRecord>();
        var textures = new Dictionary<FormKey, string?[]>();
        var formLists = new Dictionary<FormKey, FormKey[]>();
        var classes = new Dictionary<FormKey, byte[]>();
        var forms = new Dictionary<FormKey, FormInfo>();
        var failures = new List<(string, string)>();
        var editorIds = new List<FormInfo>();
        var firstNames = new Dictionary<FormKey, string>();
        for (int i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            string plugin = loadOrder.Plugins[i].Name;
            if (part.Error is { } error) failures.Add((plugin, error));
            foreach (var (npc, outfit) in part.Npcs)
            {
                npcs[npc.Key] = npc;
                if (npc.EditorId is { Length: > 0 } name) firstNames.TryAdd(npc.Key, name);
                if (!history.TryGetValue(npc.Key, out var list)) history[npc.Key] = list = [];
                list.Add(new(plugin, outfit));
            }
            foreach (var r in part.Outfits) outfits[r.Key] = r;
            foreach (var r in part.Races) races[r.Key] = r;
            foreach (var r in part.NpcLists) npcLists[r.Key] = r;
            foreach (var r in part.ItemLists) itemLists[r.Key] = r;
            foreach (var r in part.Armors) armors[r.Key] = r;
            foreach (var r in part.Addons) addons[r.Key] = r;
            foreach (var (key, value) in part.TextureSets) textures[key] = value;
            foreach (var (key, value) in part.FormLists) formLists[key] = value;
            foreach (var (key, value) in part.Classes) classes[key] = value;
            foreach (var f in part.Forms)
            {
                forms[f.Key] = f;
                if (f.EditorId is { Length: > 0 }) editorIds.Add(f);
            }
        }
        foreach (var (key, npc) in npcs.ToList())
        {
            npcs[key] = npc with { OutfitHistory = history[key], EditorId = firstNames.GetValueOrDefault(key) };
        }

        var world = new GameWorld(loadOrder.Plugins.Select(p => new PluginSlot(p.Name, p.Mod, p.IsLight)))
        {
            Npcs = npcs, Outfits = outfits, Races = races, NpcLists = npcLists, ItemLists = itemLists,
            Armors = armors, AddonRaces = addons.ToDictionary(a => a.Key, a => a.Value.Races), Addons = addons, TextureSets = textures, FormLists = formLists, ClassSkills = classes, Forms = forms, Failures = failures,
        };
        foreach (var f in editorIds) world._byEditorId.TryAdd(f.EditorId!, f);
        return world;
    }

    private static PluginPart Read(ActivePlugin plugin)
    {
        var part = new PluginPart();
        try
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(new ModPath(ModKey.FromFileName(plugin.Name), plugin.FullPath), SkyrimRelease.SkyrimSE);
            Each(part, mod.Npcs, n => part.Npcs.Add((Npc(n, plugin.Name, part), n.DefaultOutfit.FormKey)));
            Each(part, mod.Outfits, o =>
            {
                part.Forms.Add(new(o.FormKey, FormKind.Outfit, o.EditorID, null));
                part.Outfits.Add(new(o.FormKey, o.EditorID, plugin.Name, (o.Items ?? []).Select(i => i.FormKey).ToArray()));
            });
            Each(part, mod.Races, r =>
            {
                part.Forms.Add(new(r.FormKey, FormKind.Race, r.EditorID, r.Name?.String));
                part.Races.Add(new(r.FormKey, r.EditorID, r.Name?.String, (r.Keywords ?? []).Select(k => k.FormKey).ToArray(), r.Flags.HasFlag(Race.Flag.Child), r.ArmorRace.FormKey)
                {
                    SkillBoosts = Boosts(r), Skeleton = r.SkeletalModel?.Male?.File.GivenPath, FemaleSkeleton = r.SkeletalModel?.Female?.File.GivenPath, Skin = r.Skin.FormKey,
                });
            });
            Each(part, mod.LeveledNpcs, l =>
            {
                part.Forms.Add(new(l.FormKey, FormKind.LeveledNpc, l.EditorID, null));
                part.NpcLists.Add(new(l.FormKey, l.EditorID, (int)Math.Round(l.ChanceNone.Value * 100), l.Flags.HasFlag(LeveledNpc.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer), false,
                    (l.Entries ?? []).Where(e => e.Data is not null).Select(e => new ListEntry(e.Data!.Reference.FormKey, e.Data.Level, e.Data.Count)).ToArray()));
            });
            Each(part, mod.LeveledItems, l =>
            {
                part.Forms.Add(new(l.FormKey, FormKind.LeveledItem, l.EditorID, null));
                part.ItemLists.Add(new(l.FormKey, l.EditorID, (int)Math.Round(l.ChanceNone.Value * 100), l.Flags.HasFlag(LeveledItem.Flag.CalculateFromAllLevelsLessThanOrEqualPlayer),
                    l.Flags.HasFlag(LeveledItem.Flag.UseAll),
                    (l.Entries ?? []).Where(e => e.Data is not null).Select(e => new ListEntry(e.Data!.Reference.FormKey, e.Data.Level, e.Data.Count)).ToArray()));
            });
            Each(part, mod.Armors, a =>
            {
                part.Forms.Add(new(a.FormKey, FormKind.Armor, a.EditorID, a.Name?.String));
                part.Armors.Add(new(a.FormKey, a.EditorID, a.Name?.String, plugin.Name, a.Armature.Select(x => x.FormKey).ToArray(), (uint)(a.BodyTemplate?.FirstPersonFlags ?? 0)));
            });
            Each(part, mod.ArmorAddons, a => part.Addons.Add(new(a.FormKey, a.EditorID, a.AdditionalRaces.Select(r => r.FormKey).Prepend(a.Race.FormKey).ToArray(), (uint)(a.BodyTemplate?.FirstPersonFlags ?? 0),
                Model(a.WorldModel?.Female, a.Priority?.Female, a.WeightSliderEnabled?.Female, a.SkinTexture?.Female.FormKeyNullable),
                Model(a.WorldModel?.Male, a.Priority?.Male, a.WeightSliderEnabled?.Male, a.SkinTexture?.Male.FormKeyNullable))));
            Each(part, mod.TextureSets, t => part.TextureSets.Add((t.FormKey,
                [t.Diffuse?.GivenPath, t.NormalOrGloss?.GivenPath, t.EnvironmentMaskOrSubsurfaceTint?.GivenPath, t.GlowOrDetailMap?.GivenPath, t.Height?.GivenPath, t.Environment?.GivenPath, t.Multilayer?.GivenPath, t.BacklightMaskOrSpecular?.GivenPath])));
            Each(part, mod.FormLists, l =>
            {
                part.Forms.Add(new(l.FormKey, FormKind.FormList, l.EditorID, null));
                part.FormLists.Add((l.FormKey, l.Items.Select(i => i.FormKey).ToArray()));
            });
            Each(part, mod.Keywords, r => part.Forms.Add(new(r.FormKey, FormKind.Keyword, r.EditorID, null)));
            Each(part, mod.Factions, r => part.Forms.Add(new(r.FormKey, FormKind.Faction, r.EditorID, r.Name?.String)));
            Each(part, mod.Classes, r =>
            {
                part.Forms.Add(new(r.FormKey, FormKind.Class, r.EditorID, r.Name?.String));
                part.Classes.Add((r.FormKey, BySkill(r.SkillWeights.Select(w => (w.Key - Skill.OneHanded, w.Value)))));
            });
            Each(part, mod.CombatStyles, r => part.Forms.Add(new(r.FormKey, FormKind.CombatStyle, r.EditorID, null)));
            Each(part, mod.VoiceTypes, r => part.Forms.Add(new(r.FormKey, FormKind.VoiceType, r.EditorID, null)));
            Each(part, mod.Spells, r => part.Forms.Add(new(r.FormKey, FormKind.Spell, r.EditorID, r.Name?.String)));
            Each(part, mod.Perks, r => part.Forms.Add(new(r.FormKey, FormKind.Perk, r.EditorID, r.Name?.String)));
            Each(part, mod.Locations, r => part.Forms.Add(new(r.FormKey, FormKind.Location, r.EditorID, r.Name?.String)));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            part.Error = ex.Message;
        }
        return part;
    }

    /// <summary>Reads a group; a malformed record ends the group but keeps what was read.</summary>
    private static void Each<T>(PluginPart part, IEnumerable<T> records, Action<T> read)
    {
        try
        {
            foreach (var record in records) read(record);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            part.Error ??= $"{typeof(T).Name}: {ex.Message}";
        }
    }

    /// <summary>Values in the order SPID numbers the skills (0 = One-handed ... 17 = Enchanting).</summary>
    private static T[] BySkill<T>(IEnumerable<(int Skill, T Value)> values)
    {
        var result = new T[18];
        foreach (var (skill, value) in values)
        {
            if (skill is >= 0 and < 18) result[skill] = value;
        }
        return result;
    }

    private static sbyte[] Boosts(IRaceGetter race) =>
        BySkill(new[] { race.SkillBoost0, race.SkillBoost1, race.SkillBoost2, race.SkillBoost3, race.SkillBoost4, race.SkillBoost5, race.SkillBoost6 }
            .Where(b => b is not null).Select(b => (b.Skill - ActorValue.OneHanded, b.Boost)));

    private static AddonModel Model(IModelGetter? model, byte? priority, bool? weighted, FormKey? skin) =>
        new(model?.File.GivenPath, (model?.AlternateTextures ?? []).Select(t => new TextureSwap(t.Name, t.Index, t.NewTexture.FormKey)).ToArray(), priority ?? 0, weighted ?? false, skin ?? FormKey.Null);

    private static NpcRecord Npc(INpcGetter n, string plugin, PluginPart part)
    {
        var configuration = n.Configuration;
        part.Forms.Add(new(n.FormKey, FormKind.Npc, n.EditorID, n.Name?.String));
        var skills = BySkill((n.PlayerSkills?.SkillValues ?? new Dictionary<Skill, byte>()).Select(s => (s.Key - Skill.OneHanded, s.Value)));
        return new NpcRecord
        {
            Key = n.FormKey, Plugin = plugin, EditorId = n.EditorID, Name = n.Name?.String,
            Template = n.Template.FormKey, TemplateFlags = configuration.TemplateFlags,
            Female = configuration.Flags.HasFlag(NpcConfiguration.Flag.Female),
            Unique = configuration.Flags.HasFlag(NpcConfiguration.Flag.Unique),
            Summonable = configuration.Flags.HasFlag(NpcConfiguration.Flag.Summonable),
            AutoSkills = configuration.Flags.HasFlag(NpcConfiguration.Flag.AutoCalcStats),
            IsPreset = configuration.Flags.HasFlag(NpcConfiguration.Flag.IsCharGenFacePreset),
            Level = configuration.Level is INpcLevelGetter level ? level.Level : 0,
            LevelMult = configuration.Level is IPcLevelMultGetter mult ? mult.LevelMult : 0,
            MinLevel = configuration.CalcMinLevel, MaxLevel = configuration.CalcMaxLevel,
            Race = n.Race.FormKey, Class = n.Class.FormKey, CombatStyle = n.CombatStyle.FormKey, Voice = n.Voice.FormKey, Skin = n.WornArmor.FormKey,
            Weight = n.Weight, SkinTone = n.TextureLighting is { } tone ? tone.ToArgb() & 0xFFFFFF : null,
            Outfit = n.DefaultOutfit.FormKey, SleepOutfit = n.SleepingOutfit.FormKey,
            Factions = n.Factions.Where(f => f.Rank >= 0).Select(f => f.Faction.FormKey).ToArray(),
            DormantFactions = n.Factions.Where(f => f.Rank < 0).Select(f => f.Faction.FormKey).ToArray(),
            Keywords = (n.Keywords ?? []).Select(k => k.FormKey).ToArray(),
            Spells = (n.ActorEffect ?? []).Select(s => s.FormKey).ToArray(),
            Perks = (n.Perks ?? []).Select(p => p.Perk.FormKey).ToArray(),
            Skills = skills,
        };
    }
}
