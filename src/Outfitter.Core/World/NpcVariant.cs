using Mutagen.Bethesda.Plugins;
using TemplateFlag = Mutagen.Bethesda.Skyrim.NpcConfiguration.TemplateFlag;

namespace Outfitter.Core.World;

/// <summary>
/// One way an NPC record can turn up in game. An NPC built on a leveled template has one variant
/// per NPC the template's lists can pick; any other NPC has a single one.
/// </summary>
public sealed class NpcVariant
{
    public required NpcRecord Root { get; init; }

    /// <summary>NPC records the leveled lists picked on the way, first pick first.</summary>
    public required IReadOnlyList<NpcRecord> Picks { get; init; }

    /// <summary>How likely this variant is among its root's (they add up to 1).</summary>
    public required double Weight { get; init; }

    public required NpcRecord Traits { get; init; }
    public required NpcRecord Stats { get; init; }
    public required NpcRecord Factions { get; init; }
    public required NpcRecord Spells { get; init; }
    public required NpcRecord Ai { get; init; }
    public required NpcRecord Base { get; init; }
    public required NpcRecord Inventory { get; init; }
    public required NpcRecord Keywords { get; init; }

    public bool Leveled => Picks.Count > 0;
    public string Name => Base.Name ?? "";
    public override string ToString() => Leveled ? $"{Root} -> {Picks[0].EditorId}" : Root.ToString();
}

/// <param name="playerLevel">Null to follow every entry of every list, whatever the level it asks for.</param>
public sealed class VariantBuilder(IReadOnlyDictionary<FormKey, NpcRecord> npcs, IReadOnlyDictionary<FormKey, LeveledList> lists, int? playerLevel)
{
    private const int MaxVariants = 512;
    private const int MaxDepth = 16;

    private static readonly TemplateFlag[] Flags =
        [TemplateFlag.Traits, TemplateFlag.Stats, TemplateFlag.Factions, TemplateFlag.SpellList, TemplateFlag.AIData, TemplateFlag.BaseData, TemplateFlag.Inventory, TemplateFlag.Keywords];

    private sealed record Node(NpcRecord[] Sources, NpcRecord[] Picks, double Weight);

    private readonly Dictionary<FormKey, Node[]> _memo = [];
    private readonly HashSet<FormKey> _open = [];

    /// <summary>NPCs whose template lists give more variants than are followed.</summary>
    public int Truncated { get; private set; }

    public List<NpcVariant> Build()
    {
        var result = new List<NpcVariant>(npcs.Count * 2);
        foreach (var npc in npcs.Values)
        {
            if (npc.IsPreset) continue;
            foreach (var node in Expand(npc, 0)) result.Add(Variant(npc, node));
        }
        return result;
    }

    /// <summary>The ways one NPC can turn up.</summary>
    public IReadOnlyList<NpcVariant> Of(NpcRecord npc) => [.. Expand(npc, 0).Select(node => Variant(npc, node))];

    private static NpcVariant Variant(NpcRecord root, Node node) => new()
    {
        Root = root, Picks = node.Picks, Weight = node.Weight,
        Traits = node.Sources[0], Stats = node.Sources[1], Factions = node.Sources[2], Spells = node.Sources[3],
        Ai = node.Sources[4], Base = node.Sources[5], Inventory = node.Sources[6], Keywords = node.Sources[7],
    };

    private Node[] Expand(NpcRecord npc, int depth)
    {
        if (_memo.TryGetValue(npc.Key, out var known)) return known;
        Node[] own = [new(Enumerable.Repeat(npc, Flags.Length).ToArray(), [], 1)];
        if (npc.Template.IsNull || npc.TemplateFlags == 0 || depth > MaxDepth || !_open.Add(npc.Key)) return own;

        var result = new List<Node>();
        foreach (var node in Follow(npc.Template, depth + 1))
        {
            var sources = new NpcRecord[Flags.Length];
            for (int i = 0; i < Flags.Length; i++) sources[i] = npc.TemplateFlags.HasFlag(Flags[i]) ? node.Sources[i] : npc;
            result.Add(node with { Sources = sources });
        }
        _open.Remove(npc.Key);
        return _memo[npc.Key] = result.Count == 0 ? own : Merge(result);
    }

    private IEnumerable<Node> Follow(FormKey template, int depth)
    {
        if (npcs.TryGetValue(template, out var npc)) return Expand(npc, depth);
        if (!lists.TryGetValue(template, out var list) || depth > MaxDepth || !_open.Add(template)) return [];
        var nodes = new List<Node>();
        var picks = playerLevel is { } level ? Eligible(list, level) : list.Entries.Where(e => !e.Form.IsNull).ToList();
        foreach (var entry in picks)
        {
            double share = 1.0 / picks.Count;
            bool leaf = npcs.TryGetValue(entry.Form, out var picked);
            foreach (var node in Follow(entry.Form, depth + 1))
                nodes.Add(new(node.Sources, leaf ? [picked!, .. node.Picks] : node.Picks, node.Weight * share));
        }
        _open.Remove(template);
        return nodes;
    }

    /// <summary>The entries a leveled list can give at this level.</summary>
    public static IReadOnlyList<ListEntry> Eligible(LeveledList list, int level)
    {
        var below = list.Entries.Where(e => e.Level <= level && !e.Form.IsNull).ToList();
        if (below.Count == 0 || list.AllBelow || list.UseAll) return below;
        int best = below.Max(e => e.Level);
        return below.Where(e => e.Level == best).ToList();
    }

    /// <summary>Picks that give the same NPC in every respect count once, with their weights added.</summary>
    private Node[] Merge(List<Node> nodes)
    {
        var merged = nodes.GroupBy(n => string.Join('|', n.Sources.Concat(n.Picks).Select(s => s.Key.ToString())))
            .Select(g => g.First() with { Weight = g.Sum(n => n.Weight) })
            .OrderByDescending(n => n.Weight).ToArray();
        if (merged.Length <= MaxVariants) return Normalize(merged);
        Truncated++;
        return Normalize(merged[..MaxVariants]);
    }

    private static Node[] Normalize(Node[] nodes)
    {
        double total = nodes.Sum(n => n.Weight);
        return total <= 0 ? nodes : nodes.Select(n => n with { Weight = n.Weight / total }).ToArray();
    }
}
