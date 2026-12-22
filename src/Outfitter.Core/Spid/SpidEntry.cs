namespace Outfitter.Core.Spid;

/// <summary>What a SPID line gives, as its key spells it.</summary>
public enum SpidType { Form, Spell, Perk, Item, Shout, LevSpell, Package, Outfit, Keyword, Faction, SleepOutfit, Skin }

public enum SpidFamily { Normal, Death, Linked, ExclusiveGroup }

/// <summary>A form as a config spells it: "0x800~Mod.esp", "0x1BCC0", "Mod.esp" or an EditorID.</summary>
public readonly record struct FormText(string Text, uint? Id, string? Plugin, string? EditorId)
{
    /// <summary>A whole plugin, as a filter: every NPC of that plugin.</summary>
    public bool IsPluginOnly => Id is null && Plugin is not null;

    public override string ToString() => Text;
}

public sealed record StringFilters(IReadOnlyList<string> All, IReadOnlyList<string> Not, IReadOnlyList<string> Match, IReadOnlyList<string> Any)
{
    public static readonly StringFilters None = new([], [], [], []);
    public bool IsEmpty => All.Count + Not.Count + Match.Count + Any.Count == 0;
}

public sealed record FormFilters(IReadOnlyList<FormText> All, IReadOnlyList<FormText> Not, IReadOnlyList<FormText> Match)
{
    public static readonly FormFilters None = new([], [], []);
    public bool IsEmpty => All.Count + Not.Count + Match.Count == 0;
}

/// <summary>Inclusive bounds; null is unbounded.</summary>
public readonly record struct LevelRange(int? Min, int? Max)
{
    public bool Contains(double value) => (Min is not { } min || value >= min) && (Max is not { } max || value <= max);
    public override string ToString() => $"{Min?.ToString() ?? ""}/{Max?.ToString() ?? ""}";
}

public sealed record SkillRange(int Skill, LevelRange Range, bool ClassWeight);

public sealed record LevelFilters(LevelRange? Actor, IReadOnlyList<SkillRange> Skills)
{
    public static readonly LevelFilters None = new(null, []);
    public bool IsEmpty => Actor is null && Skills.Count == 0;
}

/// <summary>Null means the line does not care.</summary>
public sealed record TraitFilters(bool? Female, bool? Unique, bool? Summonable, bool? Child, bool? Leveled, bool? Teammate, bool? StartsDead)
{
    public static readonly TraitFilters None = new(null, null, null, null, null, null, null);
}

/// <summary>Where a line stands: the file SPID reads, the mod it comes from, its line number (from 1).</summary>
public sealed record SpidLine(string File, string Mod, int Number, string Text);

/// <summary>One distribution line SPID accepts.</summary>
public sealed record SpidEntry
{
    public required SpidLine Line { get; init; }
    public required SpidFamily Family { get; init; }
    public required SpidType Type { get; init; }

    /// <summary>"Final": no later distribution (linked, on death) may replace this outfit.</summary>
    public bool Final { get; init; }

    public required FormText Form { get; init; }
    public StringFilters Strings { get; init; } = StringFilters.None;
    public FormFilters Forms { get; init; } = FormFilters.None;
    public LevelFilters Levels { get; init; } = LevelFilters.None;
    public TraitFilters Traits { get; init; } = TraitFilters.None;

    /// <summary>0 to 1.</summary>
    public double Chance { get; init; } = 1;

    /// <summary>"!" after the chance: the same actor always gets the same roll.</summary>
    public bool Deterministic { get; init; }

    /// <summary>The chance as written, in percent.</summary>
    public double Percent => Chance * 100;

    /// <summary>Remarks that do not stop SPID but mean the line does not do what its author wanted.</summary>
    public IReadOnlyList<string> Remarks { get; init; } = [];
}

/// <summary>"ExclusiveGroup = Name|Form,Form,-Form": an NPC having one of them gets none of the others.</summary>
public sealed record SpidExclusiveGroup(SpidLine Line, string Name, IReadOnlyList<FormText> Forms, IReadOnlyList<FormText> Excluded);

/// <summary>A line SPID rejects, and why.</summary>
public sealed record SpidRejected(SpidLine Line, string Reason);

/// <summary>Everything one _DISTR.ini holds, in the order SPID walks it.</summary>
public sealed record SpidFile(string Name, string Mod, string FullPath, IReadOnlyList<SpidEntry> Entries, IReadOnlyList<SpidExclusiveGroup> Groups,
    IReadOnlyList<SpidRejected> Rejected, IReadOnlyList<string> HiddenCopies);
