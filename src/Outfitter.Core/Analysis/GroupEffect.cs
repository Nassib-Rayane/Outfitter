using Mutagen.Bethesda.Plugins;

namespace Outfitter.Core.Analysis;

/// <summary>An outfit whose share of a group changes. A null outfit stands for "their own outfit".</summary>
public sealed record GroupEffect(string Group, FormKey? Outfit, string Name, double Before, double After)
{
    /// <summary>Below this many points a change is noise.</summary>
    private const double Noticeable = 0.05;

    public double Change => After - Before;

    public static IReadOnlyList<GroupReport> Reports(OutfitAnalysis analysis) =>
        [.. NpcGroup.Known.Select(g => GroupReport.For(analysis, g)).Where(r => r.Npcs > 0)];

    /// <summary>What a change does to every known group, biggest differences first.</summary>
    public static IReadOnlyList<GroupEffect> Between(IReadOnlyList<GroupReport> before, IReadOnlyList<GroupReport> after)
    {
        var result = new List<GroupEffect>();
        foreach (var now in after)
        {
            if (before.FirstOrDefault(b => b.Name == now.Name) is not { } then) continue;
            Add(null, "(their own outfit)", then.DefaultPercent, now.DefaultPercent);
            var old = then.Distributed.ToDictionary(o => o.Outfit);
            foreach (var outfit in now.Distributed) Add(outfit.Outfit, outfit.Name, old.Remove(outfit.Outfit, out var o) ? o.Percent : 0, outfit.Percent);
            foreach (var gone in old.Values) Add(gone.Outfit, gone.Name, gone.Percent, 0);

            void Add(FormKey? outfit, string name, double was, double percent)
            {
                if (Math.Abs(percent - was) >= Noticeable) result.Add(new(now.Name, outfit, name, was, percent));
            }
        }
        return [.. result.GroupBy(e => e.Group).OrderByDescending(g => g.Max(e => Math.Abs(e.Change))).SelectMany(g => g.OrderByDescending(e => Math.Abs(e.Change)))];
    }
}
