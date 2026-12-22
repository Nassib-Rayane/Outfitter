using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core.World;

namespace Outfitter.Core.Layers;

/// <summary>
/// What Dynamic NPCs merged at the last launch, read from the report it writes. Its merge rules
/// are its own; reading its result is surer than guessing them.
/// </summary>
public sealed partial class DynamicNpcsReport
{
    public const string FileName = "DynamicNPCs_Report.html";

    private sealed record Change(char Sign, string Field, uint Form, string By);

    private sealed record Block(uint Id, bool IsOutfit, List<Change> Changes);

    private readonly List<Block> _blocks;

    public DateTime Written { get; }
    public int NpcCount => _blocks.Count(b => !b.IsOutfit);
    public int OutfitCount => _blocks.Count(b => b.IsOutfit);

    [GeneratedRegex("\"((?:[^\"\\\\]|\\\\.)*)\"")] private static partial Regex JsonString();
    [GeneratedRegex(@"^\s{1,4}\S.*\[(NPC_|OTFT):([0-9A-F]{8})\]$")] private static partial Regex Header();
    [GeneratedRegex(@"^\s+~ \[\w+\] (defaultOutfit|sleepOutfit|race|class|combatStyle|voiceType)\b.*?([0-9A-F]{8})->([0-9A-F]{8})\s+\(changed by (.+)\)$")] private static partial Regex Changed();
    [GeneratedRegex(@"^\s+([+-]) \[(\w+)\] .*\[(\w{4}):([0-9A-F]{8})\] \((?:added|removed) by (.+)\)$")] private static partial Regex Listed();

    private DynamicNpcsReport(List<Block> blocks, DateTime written)
    {
        _blocks = blocks;
        Written = written;
    }

    public static DynamicNpcsReport? Read(string skseLogFolder)
    {
        string path = Path.Combine(skseLogFolder, FileName);
        return File.Exists(path) ? Parse(File.ReadAllText(path), File.GetLastWriteTime(path)) : null;
    }

    public static DynamicNpcsReport Parse(string html, DateTime written)
    {
        var blocks = new List<Block>();
        Block? block = null;
        foreach (Match m in JsonString().Matches(html))
        {
            string line;
            try { line = JsonSerializer.Deserialize<string>(m.Value)!; }
            catch (JsonException) { continue; }
            if (line.Length == 0)
            {
                block = null;
            }
            else if (Header().Match(line) is { Success: true } header)
            {
                blocks.Add(block = new(Hex(header.Groups[2].Value), header.Groups[1].Value == "OTFT", []));
            }
            else if (block is not null && Changed().Match(line) is { Success: true } changed)
            {
                block.Changes.Add(new('~', changed.Groups[1].Value, Hex(changed.Groups[3].Value), changed.Groups[4].Value));
            }
            else if (block is not null && Listed().Match(line) is { Success: true } listed)
            {
                block.Changes.Add(new(listed.Groups[1].Value[0], listed.Groups[3].Value, Hex(listed.Groups[4].Value), listed.Groups[5].Value));
            }
        }
        return new(blocks, written);
    }

    private static uint Hex(string text) => uint.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    internal void Apply(LayeredWorld layered)
    {
        const string by = "Dynamic NPCs";
        var world = layered.World;
        foreach (var block in _blocks)
        {
            if (world.KeyOfRuntime(block.Id) is not { } key) continue;
            if (block.IsOutfit)
            {
                if (!layered.Outfits.TryGetValue(key, out var outfit)) continue;
                var items = outfit.Items.ToList();
                foreach (var change in block.Changes)
                {
                    if (world.KeyOfRuntime(change.Form) is not { } item) continue;
                    if (change.Sign == '+') items.Add(item);
                    else items.Remove(item);
                    layered.Add(key, new(by, world.ModOf(change.By), change.By, change.Sign == '+' ? "adds" : "removes", item));
                }
                layered.Outfits[key] = outfit with { Items = [.. items] };
                continue;
            }

            if (!layered.Npcs.TryGetValue(key, out var npc)) continue;
            foreach (var change in block.Changes)
            {
                var form = change.Form == 0 ? FormKey.Null : world.KeyOfRuntime(change.Form);
                if (form is not { } value) continue;
                npc = (change.Sign, change.Field) switch
                {
                    ('~', "defaultOutfit") => npc with { Outfit = value },
                    ('~', "sleepOutfit") => npc with { SleepOutfit = value },
                    ('~', "race") => npc with { Race = value },
                    ('~', "class") => npc with { Class = value },
                    ('~', "combatStyle") => npc with { CombatStyle = value },
                    ('~', "voiceType") => npc with { Voice = value },
                    ('+', "FACT") => npc with { Factions = [.. npc.Factions, value] },
                    ('-', "FACT") => npc with { Factions = [.. npc.Factions.Where(f => f != value)] },
                    ('+', "KYWD") => npc with { Keywords = [.. npc.Keywords, value] },
                    ('-', "KYWD") => npc with { Keywords = [.. npc.Keywords.Where(k => k != value)] },
                    ('+', "SPEL") => npc with { Spells = [.. npc.Spells, value] },
                    ('+', "PERK") => npc with { Perks = [.. npc.Perks, value] },
                    _ => npc,
                };
                if (change.Field == "defaultOutfit") layered.Add(npc, new(by, world.ModOf(change.By), change.By, "restores the choice of", value));
            }
            layered.Npcs[key] = npc;
        }
    }
}
