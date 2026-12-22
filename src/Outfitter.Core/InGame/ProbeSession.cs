using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace Outfitter.Core.InGame;

/// <summary>An armor an actor has, and the outfit it came with (null: from anywhere else).</summary>
public sealed record WornItem(FormKey Armor, FormKey? Outfit);

/// <summary>One actor as OutfitterProbe saw it, a few seconds after it appeared.</summary>
public sealed class ProbeActor
{
    public required string Reference { get; init; }

    /// <summary>Its NPC record; for a leveled actor, the record that was placed.</summary>
    public required FormKey Root { get; init; }

    /// <summary>For a leveled actor, the NPC its lists picked.</summary>
    public FormKey Pick { get; init; }
    public FormKey BaseTemplate { get; init; }
    public required string Name { get; init; }
    public FormKey Race { get; init; }
    public bool Female { get; init; }
    public int Level { get; init; }
    public IReadOnlyList<string> Keywords { get; init; } = [];
    public IReadOnlyList<FormKey> Factions { get; init; } = [];
    public IReadOnlyList<int> Skills { get; init; } = [];
    public FormKey DefaultOutfit { get; init; }
    public required IReadOnlyList<WornItem> Worn { get; init; }

    /// <summary>What it wore at later looks, when that changed.</summary>
    public List<IReadOnlyList<WornItem>> Later { get; } = [];

    /// <summary>The outfit it was dressed with: its default one, or the one SPID gave it. Null when it wears nothing from an outfit.</summary>
    public FormKey? WornOutfit => OutfitOf(Worn, DefaultOutfit);

    /// <summary>An outfit handed out counts over left-overs of the default one.</summary>
    public static FormKey? OutfitOf(IReadOnlyList<WornItem> worn, FormKey byDefault)
    {
        var outfits = worn.Where(w => w.Outfit is not null).GroupBy(w => w.Outfit!.Value).OrderByDescending(g => g.Key != byDefault).ThenByDescending(g => g.Count()).ToList();
        return outfits.Count == 0 ? null : outfits[0].Key;
    }
}

/// <summary>What OutfitterProbe wrote during one game session.</summary>
/// <param name="Root">Its NPC record; for a leveled actor, the record that was placed.</param>
/// <param name="Pick">For a leveled actor, the NPC its list picked.</param>
public sealed record MetActor(string Reference, FormKey Root, FormKey Pick, string Name);

public sealed class ProbeSession
{
    public const string FolderName = "OutfitterProbe";

    public required string Path { get; init; }
    public DateTime Started { get; private set; }

    /// <summary>Default outfit of every NPC record once all plugins had their say.</summary>
    public Dictionary<FormKey, FormKey> NpcOutfits { get; } = [];
    public Dictionary<FormKey, FormKey[]> OutfitItems { get; } = [];

    /// <summary>Every actor that loaded, even those gone before their clothes were looked at.</summary>
    public Dictionary<string, MetActor> Met { get; } = [];
    public List<ProbeActor> Actors { get; } = [];

    /// <summary>The player's level when the first NPC was seen; which NPCs lists pick depends on it.</summary>
    public int? PlayerLevel { get; private set; }

    public static IReadOnlyList<string> Files(string skseLogFolder)
    {
        string folder = System.IO.Path.Combine(skseLogFolder, FolderName);
        return Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "*.jsonl").OrderDescending()] : [];
    }

    public static ProbeSession Read(string path)
    {
        var session = new ProbeSession { Path = path };
        var byReference = new Dictionary<string, ProbeActor>();
        // The game may be writing it right now.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
        {
            JsonDocument document;
            try { document = JsonDocument.Parse(line); }
            catch (JsonException) { continue; }  // a line cut short by the end of the game
            using (document)
            {
                var e = document.RootElement;
                switch (e.GetProperty("ev").GetString())
                {
                    case "session":
                        session.Started = DateTime.Parse(e.GetProperty("started").GetString()!, System.Globalization.CultureInfo.InvariantCulture);
                        break;
                    case "npc" when Form(e, "form") is { } npc:
                        session.NpcOutfits[npc] = Form(e, "outfit") ?? FormKey.Null;
                        break;
                    case "outfit" when Form(e, "form") is { } outfit:
                        session.OutfitItems[outfit] = [.. e.GetProperty("items").EnumerateArray().Select(i => Parse(i.GetString()) ?? FormKey.Null)];
                        break;
                    case "met":
                        string who = e.GetProperty("ref").GetString()!;
                        session.Met[who] = new(who, Form(e, "original") ?? Form(e, "base") ?? FormKey.Null, Form(e, "template") ?? FormKey.Null, e.GetProperty("name").GetString()!);
                        if (e.TryGetProperty("player", out var level)) session.PlayerLevel ??= level.GetInt32();
                        break;
                    case "actor":
                        string reference = e.GetProperty("ref").GetString()!;
                        var worn = Items(e.GetProperty("worn"));
                        if (e.GetProperty("look").GetInt32() > 0)
                        {
                            if (byReference.TryGetValue(reference, out var known)) known.Later.Add(worn);
                            break;
                        }
                        var actor = new ProbeActor
                        {
                            Reference = reference, Root = Form(e, "original") ?? Form(e, "base") ?? FormKey.Null, Pick = Form(e, "template") ?? FormKey.Null,
                            BaseTemplate = Form(e, "baseTemplate") ?? FormKey.Null, Name = e.GetProperty("name").GetString()!, Race = Form(e, "race") ?? FormKey.Null,
                            Female = e.GetProperty("female").GetBoolean(), Level = e.GetProperty("level").GetInt32(),
                            Keywords = [.. e.GetProperty("keywords").EnumerateArray().Select(k => k.GetString()!)],
                            Factions = [.. e.GetProperty("factions").EnumerateArray().Select(f => Parse(f.GetString()) ?? FormKey.Null)],
                            Skills = e.TryGetProperty("skills", out var skills) ? [.. skills.EnumerateArray().Select(s => s.GetInt32())] : [],
                            DefaultOutfit = Form(e, "outfit") ?? FormKey.Null, Worn = worn,
                        };
                        if (e.TryGetProperty("player", out var player)) session.PlayerLevel ??= player.GetInt32();
                        byReference[reference] = actor;
                        session.Actors.Add(actor);
                        session.Met.TryAdd(reference, new(reference, actor.Root, actor.Pick, actor.Name));
                        break;
                }
            }
        }
        return session;
    }

    private static List<WornItem> Items(JsonElement items) =>
        [.. items.EnumerateArray().Select(i => new WornItem(Parse(i[0].GetString()) ?? FormKey.Null, Parse(i[1].GetString())))];

    private static FormKey? Form(JsonElement e, string name) => e.TryGetProperty(name, out var value) ? Parse(value.GetString()) : null;

    private static FormKey? Parse(string? text) => text is not null && FormKey.TryFactory(text, out var key) ? key : null;
}
