using Mutagen.Bethesda.Plugins;
using Outfitter.Core.World;

namespace Outfitter.Core.Layers;

/// <summary>One change something made to an NPC's outfit, or to an outfit's content.</summary>
/// <param name="By">What made it: "Plugin", "Dynamic NPCs", "SkyPatcher"...</param>
/// <param name="Mod">The MO2 mod the change comes from, when known.</param>
/// <param name="Where">Plugin, or "file:line".</param>
public sealed record LayerStep(string By, string? Mod, string Where, string What, FormKey Outfit);

/// <summary>
/// NPCs and outfits as they stand when SPID starts handing outfits out: the load order, then
/// what Dynamic NPCs merged, then what SkyPatcher changed.
/// </summary>
public sealed class LayeredWorld
{
    private readonly Dictionary<FormKey, List<LayerStep>> _npcSteps = [];
    private readonly Dictionary<FormKey, List<LayerStep>> _outfitSteps = [];
    private readonly Dictionary<FormKey, NpcRecord> _loaded;

    public GameWorld World { get; }
    public Dictionary<FormKey, NpcRecord> Npcs { get; }
    public Dictionary<FormKey, OutfitRecord> Outfits { get; }

    /// <summary>Races with the keywords SkyPatcher adds to them.</summary>
    public Dictionary<FormKey, RaceRecord> Races { get; }

    /// <summary>Pieces outfits name that exist nowhere.</summary>
    public Dictionary<FormKey, FormKey[]> Missing { get; } = [];

    public DynamicNpcsReport? DynamicNpcs { get; }
    public IReadOnlyList<SkyLine> SkyLines { get; }

    public LayeredWorld(GameWorld world, DynamicNpcsReport? dynamicNpcs, IReadOnlyList<SkyLine> skyLines)
    {
        World = world;
        _loaded = Templates.Copy(world.Npcs);
        Npcs = new(_loaded);
        Races = new(world.Races);
        Outfits = new(world.Outfits);
        foreach (var outfit in world.Outfits.Values)
        {
            // The game drops references to records that do not exist when it loads the outfit.
            var missing = outfit.Items.Where(i => world.Find(i) is null).ToArray();
            if (missing.Length == 0) continue;
            Missing[outfit.Key] = missing;
            Outfits[outfit.Key] = outfit with { Items = [.. outfit.Items.Where(i => !missing.Contains(i))] };
        }
        foreach (var npc in _loaded.Values.Where(n => !n.Outfit.IsNull && !world.Outfits.ContainsKey(n.Outfit))) Npcs[npc.Key] = npc with { Outfit = default };
        DynamicNpcs = dynamicNpcs;
        SkyLines = skyLines;
        dynamicNpcs?.Apply(this);
        new SkyPatcherLayer(this).Apply(skyLines);
    }

    /// <summary>
    /// Whether SPID leaves an NPC in its own outfit whatever its lines say. SPID notes every NPC's
    /// outfit while the plugins load; when Dynamic NPCs or SkyPatcher has changed it since, SPID
    /// takes that for a script's doing and never puts its own outfit on.
    /// </summary>
    public bool KeepsSpidOut(NpcRecord npc) =>
        _loaded.TryGetValue(npc.Key, out var loaded) && World.Outfits.ContainsKey(loaded.Outfit) && Npcs.TryGetValue(npc.Key, out var now) && now.Outfit != loaded.Outfit;

    /// <summary>Who decided the default outfit of an NPC record, first to last.</summary>
    public IReadOnlyList<LayerStep> StepsOf(NpcRecord npc)
    {
        var steps = new List<LayerStep>();
        FormKey previous = default;
        foreach (var (plugin, outfit) in npc.OutfitHistory)
        {
            if (steps.Count > 0 && outfit == previous) continue;
            steps.Add(new("Plugin", World.ModOf(plugin), plugin, (steps.Count == 0 ? "sets" : "changes to") + (npc.OutfitFrom is { } template ? $" (on {template}, its template)" : ""), outfit));
            previous = outfit;
        }
        if (_npcSteps.TryGetValue(npc.Key, out var later)) steps.AddRange(later);
        return steps;
    }

    public IReadOnlyList<LayerStep> StepsOf(FormKey outfit) => _outfitSteps.GetValueOrDefault(outfit) ?? [];

    /// <summary>Whether every armor of an outfit has a model for a race.</summary>
    public bool CanWear(FormKey outfit, FormKey race)
    {
        if (!Outfits.TryGetValue(outfit, out var record)) return true;
        var armorRace = World.Races.GetValueOrDefault(race)?.ArmorRace ?? default;
        foreach (var item in record.Items)
        {
            if (!World.Armors.TryGetValue(item, out var armor)) continue;
            if (!armor.Addons.Any(a => World.AddonRaces.TryGetValue(a, out var races) && (races.Contains(race) || (!armorRace.IsNull && races.Contains(armorRace))))) return false;
        }
        return true;
    }

    internal void Add(NpcRecord npc, LayerStep step)
    {
        if (!_npcSteps.TryGetValue(npc.Key, out var list)) _npcSteps[npc.Key] = list = [];
        list.Add(step);
    }

    internal void Add(FormKey outfit, LayerStep step)
    {
        if (!_outfitSteps.TryGetValue(outfit, out var list)) _outfitSteps[outfit] = list = [];
        list.Add(step);
    }
}
