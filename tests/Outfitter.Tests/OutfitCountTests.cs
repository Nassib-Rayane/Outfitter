using Mutagen.Bethesda.Plugins;
using Outfitter.Core.InGame;

namespace Outfitter.Tests;

public class OutfitCountTests
{
    private static OutfitCount Count(int actors, double chance, int seen) => OutfitCount.From(FormKey.Null, Enumerable.Repeat(chance, actors).ToList(), seen);

    [Fact]
    public void CountsThePredictionExplainsAreAccidents()
    {
        Assert.True(Count(100, 0.1, 13).IsAccident);
        Assert.True(Count(50, 0.0004, 1).IsAccident);  // rare, seen once: 2 %
        Assert.Equal(0.25, Count(2, 0.5, 2).Luck, 9);
        Assert.Equal(0.25, Count(2, 0.5, 0).Luck, 9);
    }

    [Fact]
    public void CountsItCannotExplainAreNot()
    {
        Assert.False(Count(100, 0.1, 30).IsAccident);
        Assert.False(Count(1, 1, 0).IsAccident);
        Assert.False(OutfitCount.From(FormKey.Null, [], 1).IsAccident);
    }
}
