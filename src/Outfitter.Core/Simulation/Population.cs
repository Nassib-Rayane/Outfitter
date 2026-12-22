using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Layers;
using Outfitter.Core.World;

namespace Outfitter.Core.Simulation;

/// <summary>
/// Every NPC the game can produce at a given player level, indexed by all SPID can filter on:
/// names, keywords, EditorIDs, factions, races and so on.
/// </summary>
public sealed class Population
{
    private const string RaceChild = "RaceChild";

    private readonly Dictionary<string, List<int>> _byText = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FormKey, List<int>> _byForm = [];
    private readonly Dictionary<ModKey, List<int>> _byPlugin = [];
    private readonly Dictionary<FormKey, List<int>> _byRace = [];
    private readonly Dictionary<FormKey, List<int>> _byRoot = [];
    private readonly LayeredWorld _layers;

    /// <summary>Null when the population holds the NPCs of every level at once.</summary>
    public int? PlayerLevel { get; }
    public IReadOnlyList<NpcVariant> Variants { get; }

    /// <summary>How often each variant stands in the world: placed references of its record, times its odds among them.</summary>
    public double[] PlacedWeight { get; }

    /// <summary>Each NPC record counts 1, shared among its variants.</summary>
    public double[] RecordWeight { get; }

    public int[] Levels { get; }
    public BitSet HasOutfit { get; }

    /// <summary>NPCs SPID never dresses, because another tool changed their own outfit (see <see cref="LayeredWorld.KeepsSpidOut"/>).</summary>
    public BitSet KeepsSpidOut { get; }
    public BitSet Female { get; }
    public BitSet Unique { get; }
    public BitSet Summonable { get; }
    public BitSet Child { get; }
    public BitSet Leveled { get; }

    public int Count => Variants.Count;
    public IReadOnlyCollection<FormKey> Races => _byRace.Keys;

    public Population(LayeredWorld layers, PlacedNpcs placed, int? playerLevel)
    {
        _layers = layers;
        PlayerLevel = playerLevel;
        var world = layers.World;
        var variants = new VariantBuilder(layers.Npcs, world.NpcLists, playerLevel).Build();
        Variants = variants;
        PlacedWeight = new double[variants.Count];
        RecordWeight = new double[variants.Count];
        Levels = new int[variants.Count];
        HasOutfit = new(variants.Count);
        KeepsSpidOut = new(variants.Count);
        Female = new(variants.Count);
        Unique = new(variants.Count);
        Summonable = new(variants.Count);
        Child = new(variants.Count);
        Leveled = new(variants.Count);

        for (int i = 0; i < variants.Count; i++)
        {
            var v = variants[i];
            var race = layers.Races.GetValueOrDefault(v.Traits.Race);
            RecordWeight[i] = v.Weight;
            PlacedWeight[i] = v.Weight * placed.Of(v.Root.Key);
            Levels[i] = v.Stats.LevelFor(playerLevel ?? 1);
            HasOutfit[i] = !v.Inventory.Outfit.IsNull;
            // A leveled actor gets a record of its own in game, made after the changes.
            KeepsSpidOut[i] = !v.Leveled && layers.KeepsSpidOut(v.Root);
            Female[i] = v.Traits.Female;
            Unique[i] = v.Base.Unique;
            Summonable[i] = v.Base.Summonable;
            Child[i] = race is { Child: true } || race?.EditorId?.Contains(RaceChild, StringComparison.OrdinalIgnoreCase) == true;
            Leveled[i] = v.Leveled;

            Add(_byRoot, v.Root.Key, i);
            Add(_byRace, v.Traits.Race, i);
            foreach (var id in Ids(v))
            {
                Add(_byText, id.EditorId, i);
                Add(_byForm, id.Key, i);
                Add(_byPlugin, id.Key.ModKey, i);
            }
            Add(_byText, v.Base.Name, i);
            foreach (var keyword in v.Keywords.Keywords) Add(_byText, world.Find(keyword)?.EditorId, i);
            foreach (var keyword in race?.Keywords ?? []) Add(_byText, world.Find(keyword)?.EditorId, i);

            Add(_byForm, v.Traits.Race, i);
            Add(_byForm, v.Stats.Class, i);
            Add(_byForm, v.Ai.CombatStyle, i);
            Add(_byForm, v.Traits.Voice, i);
            Add(_byForm, v.Traits.Skin, i);
            Add(_byForm, v.Inventory.Outfit, i);
            foreach (var form in v.Factions.Factions) Add(_byForm, form, i);
            foreach (var form in v.Spells.Spells) Add(_byForm, form, i);
            foreach (var form in v.Spells.Perks) Add(_byForm, form, i);
        }
    }

    /// <summary>
    /// The records an actor answers to in filters: its own, or for a leveled one the record placed
    /// and the one picked for it, plus the template either is built on.
    /// </summary>
    private IEnumerable<NpcRecord> Ids(NpcVariant v)
    {
        yield return v.Root;
        if (v.Leveled) yield return v.Picks[0];
        if (_layers.Npcs.TryGetValue(v.Root.Template, out var template)) yield return template;
    }

    /// <summary>Index lists are filled in order, so a repeated index is always the last one.</summary>
    private static void Add<T>(Dictionary<T, List<int>> index, T? key, int variant) where T : notnull
    {
        if (key is null or "" or FormKey { IsNull: true }) return;
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        if (list.Count == 0 || list[^1] != variant) list.Add(variant);
    }

    private BitSet Bits(List<int>? indices)
    {
        var bits = new BitSet(Count);
        foreach (int i in indices ?? []) bits[i] = true;
        return bits;
    }

    public BitSet OfRoot(FormKey npc) => Bits(_byRoot.GetValueOrDefault(npc));

    public BitSet OfRace(FormKey race) => Bits(_byRace.GetValueOrDefault(race));

    /// <summary>Whether a text filter would match this NPC and no other.</summary>
    public bool IsOnly(FormKey npc, string text) => Named(text) is var named && named.Any() && named.Indices().All(i => Variants[i].Root.Key == npc);

    /// <summary>NPCs with this exact name, EditorID or keyword.</summary>
    public BitSet Named(string text) => Bits(_byText.GetValueOrDefault(text));

    /// <summary>NPCs with a name, EditorID or keyword containing the text.</summary>
    public BitSet Containing(string text)
    {
        var bits = new BitSet(Count);
        foreach (var (key, indices) in _byText)
        {
            if (!key.Contains(text, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (int i in indices) bits[i] = true;
        }
        return bits;
    }

    public BitSet FromPlugin(string plugin) => Bits(_byPlugin.GetValueOrDefault(ModKey.FromFileName(plugin)));

    /// <summary>NPCs a form filter accepts: of that race, class, faction, wearing that outfit... Form lists accept what any of their forms does.</summary>
    public BitSet Having(FormKey form)
    {
        var bits = new BitSet(Count);
        Collect(form, 0);
        return bits;

        void Collect(FormKey key, int depth)
        {
            if (_layers.World.FormLists.TryGetValue(key, out var items))
            {
                if (depth < 8) foreach (var item in items) Collect(item, depth + 1);
                return;
            }
            foreach (int i in _byForm.GetValueOrDefault(key) ?? []) bits[i] = true;
        }
    }

    public BitSet AtLevel(Spid.LevelRange range)
    {
        var bits = new BitSet(Count);
        for (int i = 0; i < Levels.Length; i++)
        {
            var stats = Variants[i].Stats;
            bits[i] = PlayerLevel is null && stats.LevelMult > 0
                ? (range.Max is not { } max || max >= Math.Max(1, stats.MinLevel)) && (range.Min is not { } min || stats.MaxLevel == 0 || min <= stats.MaxLevel)
                : range.Contains(Levels[i]);
        }
        return bits;
    }

    /// <summary>NPCs with a skill, or a weight their class gives it, within a range. An NPC without a class passes any weight.</summary>
    public BitSet WithSkill(Spid.SkillRange skill)
    {
        var bits = new BitSet(Count);
        for (int i = 0; i < Count; i++)
            bits[i] = skill.ClassWeight
                ? _layers.World.ClassSkills.GetValueOrDefault(Variants[i].Stats.Class) is not { } weights || skill.Range.Contains(weights.ElementAtOrDefault(skill.Skill))
                : skill.Range.Contains(Skills(i).ElementAtOrDefault(skill.Skill));
        return bits;
    }

    private byte[][]? _skills;

    private byte[] Skills(int variant)
    {
        _skills ??= new byte[Count][];
        if (_skills[variant] is { } known) return known;
        var v = Variants[variant];
        return _skills[variant] = v.Stats.SkillsAt(Levels[variant], _layers.Races.GetValueOrDefault(v.Traits.Race), _layers.World.ClassSkills.GetValueOrDefault(v.Stats.Class));
    }
}
