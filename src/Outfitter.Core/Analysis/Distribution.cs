using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Editing;
using Outfitter.Core.Layers;
using Outfitter.Core.Spid;

namespace Outfitter.Core.Analysis;

public enum DistributionState
{
    /// <summary>NPCs get the outfit about as often as its mod planned.</summary>
    Works,

    /// <summary>NPCs get it, but clearly less often than its mod planned: lines of other mods win first.</summary>
    Weakened,

    /// <summary>The line is valid, yet no NPC ever gets the outfit.</summary>
    NoEffect,

    /// <summary>The line targets NPCs that only turn up at another player level.</summary>
    OtherLevel,

    /// <summary>SPID or SkyPatcher cannot use the line at all.</summary>
    Broken,

    /// <summary>The line is for a mod that is not installed; nothing to fix.</summary>
    Optional,

    /// <summary>The user switched the line off.</summary>
    Off,
}

/// <summary>One line, of any tool, that hands out an outfit: what it promises and what it does.</summary>
public sealed record Distribution
{
    /// <summary>"SPID" or "SkyPatcher".</summary>
    public required string Tool { get; init; }
    public required string Mod { get; init; }
    public required string File { get; init; }
    public required int Number { get; init; }

    /// <summary>Its number in its mod's own file; <see cref="Number"/> counts the lines Outfitter adds.</summary>
    public int SourceNumber { get; init; }
    public required string Text { get; init; }
    public FormKey Outfit { get; init; }

    /// <summary>EditorID, or the form as written when it does not exist.</summary>
    public required string OutfitName { get; init; }

    /// <summary>The MO2 mod the outfit itself comes from.</summary>
    public string? OutfitMod { get; init; }

    /// <summary>Percent the line announces.</summary>
    public double Declared { get; init; } = 100;

    /// <summary>Percent of its NPCs it would dress if its mod were alone.</summary>
    public double Planned { get; init; }

    /// <summary>Percent of its NPCs that really end up in the outfit.</summary>
    public double Real { get; init; }

    /// <summary>NPCs placed in the world that the line targets.</summary>
    public double Placed { get; init; }

    /// <summary>NPC records it targets, placed or not (spawned by quests, scripts...).</summary>
    public double Records { get; init; }

    public DistributionState State { get; init; }
    public string Reason { get; init; } = "";
    public IReadOnlyList<string> Remarks { get; init; } = [];

    /// <summary>Position among SPID's outfit lines, or -1.</summary>
    public int Rule { get; init; } = -1;
    public SpidLine? SpidLine { get; init; }
    public SkyLine? SkyLine { get; init; }

    /// <summary>What the user changed about the line, if anything.</summary>
    public EditedLine? Change { get; init; }

    /// <summary>The user added the line.</summary>
    public bool Added { get; init; }

    /// <summary>Whether it is the same line of the same file, whatever was changed about it since.</summary>
    public bool IsSameLine(Distribution other) => Tool == other.Tool && File == other.File && SourceNumber == other.SourceNumber;
}
