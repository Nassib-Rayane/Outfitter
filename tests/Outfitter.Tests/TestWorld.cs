using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Layers;
using Outfitter.Core.Simulation;
using Outfitter.Core.Spid;
using Outfitter.Core.World;

namespace Outfitter.Tests;

/// <summary>A tiny game: a few races, factions and outfits, and the NPCs a test adds.</summary>
internal sealed class TestWorld
{
    private readonly Dictionary<string, FormInfo> _forms = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FormKey, NpcRecord> _npcs = [];
    private readonly Dictionary<FormKey, LeveledList> _lists = [];
    private readonly Dictionary<FormKey, OutfitRecord> _outfits = [];
    private readonly Dictionary<FormKey, RaceRecord> _races = [];
    private readonly Dictionary<FormKey, ArmorRecord> _armors = [];
    private readonly Dictionary<FormKey, FormKey[]> _addons = [];
    private readonly List<SkyLine> _skyLines = [];
    private uint _next = 0x800;

    public TestWorld()
    {
        foreach (var race in new[] { "NordRace", "OrcRace", "FoxRace" }) _races[Add(race, FormKind.Race)] = new(Key(race), race, null, [], false, default);
        foreach (var faction in new[] { "BanditFaction", "GuardFaction" }) Add(faction, FormKind.Faction);
        Add("RiverwoodLocation", FormKind.Location);
        _addons[Add("NordAddon", FormKind.Other)] = [Key("NordRace")];
        _armors[Add("NordArmor", FormKind.Armor)] = new(Key("NordArmor"), "NordArmor", null, "Skyrim.esm", [Key("NordAddon")], 0);
        foreach (var outfit in new[] { "Default", "OutfitA", "OutfitB", "OutfitC", "OutfitD" }) _outfits[Add(outfit, FormKind.Outfit)] = new(Key(outfit), outfit, "Skyrim.esm", []);
        _outfits[Add("NordOnly", FormKind.Outfit)] = new(Key("NordOnly"), "NordOnly", "Skyrim.esm", [Key("NordArmor")]);
    }

    public FormKey Key(string editorId) => _forms[editorId].Key;

    private FormKey Add(string editorId, FormKind kind, string? name = null)
    {
        var key = new FormKey(ModKey.FromFileName("Skyrim.esm"), _next++);
        _forms[editorId] = new(key, kind, editorId, name);
        return key;
    }

    public FormKey Npc(string editorId, string? name = null, string? faction = null, string race = "NordRace", string? outfit = "Default", int level = 1, string? template = null)
    {
        var key = Add(editorId, FormKind.Npc, name ?? editorId);
        _npcs[key] = new NpcRecord
        {
            Key = key, Plugin = "Skyrim.esm", EditorId = editorId, Name = name ?? editorId, Level = level, Race = Key(race),
            Outfit = outfit is null ? default : Key(outfit), Factions = faction is null ? [] : [Key(faction)],
            Template = template is null ? default : Key(template),
            TemplateFlags = template is null ? 0 : (Mutagen.Bethesda.Skyrim.NpcConfiguration.TemplateFlag)0x1FFF,
        };
        return key;
    }

    public void List(string editorId, params (int Level, string Npc)[] entries)
    {
        var key = Add(editorId, FormKind.LeveledNpc);
        _lists[key] = new(key, editorId, 0, false, false, [.. entries.Select(e => new ListEntry(Key(e.Npc), e.Level, 1))]);
    }

    public void SkyPatcher(string line) => _skyLines.Add(SkyLine.Parse(SkyCategory.Npc, "npc\\test.ini", "Test", "", _skyLines.Count + 1, line)!);

    public SpidSimulator Simulate(params string[] lines) => Simulate(1, lines);

    public SpidSimulator Simulate(int level, params string[] lines) => Simulate(level, [SpidParser.Parse("Test_DISTR.ini", "Test", "", string.Join('\n', lines))]);

    public SpidSimulator Simulate(params (string Mod, string Text)[] files) => Simulate(1, [.. files.Select(f => SpidParser.Parse(f.Mod + "_DISTR.ini", f.Mod, "", f.Text))]);

    public LayeredWorld Layers() => new(GameWorld.FromRecords(["Skyrim.esm"], _forms.Values, _npcs, _outfits, _races, _lists, _armors, _addons), null, _skyLines);

    private SpidSimulator Simulate(int level, SpidFile[] files)
    {
        var layers = Layers();
        return new SpidSimulator(layers, new Population(layers, PlacedNpcs.None, level), files);
    }
}
