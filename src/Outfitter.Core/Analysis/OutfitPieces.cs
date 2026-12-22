using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Layers;

namespace Outfitter.Core.Analysis;

/// <summary>What an outfit is made of, in words.</summary>
public static class OutfitPieces
{
    /// <summary>One text per item: an armor's name, or the choices of a leveled list.</summary>
    public static IReadOnlyList<string> Of(LayeredWorld layers, FormKey outfit)
    {
        if (!layers.Outfits.TryGetValue(outfit, out var record)) return [];
        return [.. record.Items.Select(i => Describe(layers, i))];
    }

    private static string Describe(LayeredWorld layers, FormKey item)
    {
        var world = layers.World;
        if (!world.ItemLists.TryGetValue(item, out var list)) return Name(layers, item);
        var names = new List<string>();
        Collect(item, 0);
        var distinct = names.Distinct().ToList();
        if (distinct.Count == 0) return $"{list.EditorId} (empty list)";
        if (list.UseAll || distinct.Count == 1) return string.Join(" + ", distinct);
        return $"{string.Join(", ", distinct.Take(3))}{(distinct.Count > 3 ? $" or {distinct.Count - 3} more" : "")} ({(list.ChanceNone > 0 ? $"{100 - list.ChanceNone} % chance, " : "")}{list.EditorId})";

        void Collect(FormKey key, int depth)
        {
            if (depth > 8 || names.Count > 400) return;
            if (!world.ItemLists.TryGetValue(key, out var inner)) names.Add(Name(layers, key));
            else foreach (var entry in inner.Entries) Collect(entry.Form, depth + 1);
        }
    }

    private static string Name(LayeredWorld layers, FormKey key) =>
        layers.World.Armors.TryGetValue(key, out var armor) && armor.Name is { Length: > 0 } name ? name : layers.World.Describe(key);
}
