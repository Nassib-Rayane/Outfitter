using Outfitter.Core.Analysis;
using Outfitter.Core.Simulation;
using Outfitter.Core.Spid;
using Outfitter.Core.World;

namespace Outfitter.Core.Editing;

/// <summary>Who an added line is for, in the terms SPID filters with.</summary>
public sealed record Target(string Label, string Strings, string Forms)
{
    /// <summary>When it is a single NPC.</summary>
    public NpcRecord? Npc { get; init; }

    public static Target Of(NpcGroup group)
    {
        // The two lists of a SPID line must both match, so a group is either forms or names, never one or the other.
        var strings = (group.Names ?? []).Concat((group.NameParts ?? []).Select(p => "*" + p));
        return new(group.Name, string.Join(',', strings), string.Join(',', group.Forms));
    }

    /// <summary>
    /// One NPC record: by EditorID, which survives a plugin being renumbered, unless SPID would
    /// take other NPCs with it (it compares the text with names too).
    /// </summary>
    public static Target Of(NpcRecord npc, Population population) => npc.EditorId is { Length: > 0 } id && NewLine.IsSafe(id) && population.IsOnly(npc.Key, id)
        ? new(npc.ToString(), id, "") { Npc = npc }
        : new(npc.ToString(), "", $"0x{npc.Key.ID:X}~{npc.Key.ModKey.FileName}") { Npc = npc };
}

/// <summary>Writes the SPID line for an outfit the user adds.</summary>
public static class NewLine
{
    /// <summary>Whether a name can stand in a SPID line without being taken for something else.</summary>
    public static bool IsSafe(string name) => name.IndexOfAny(['|', ',', '~', '+', '*', '/', '=', ';', '#']) < 0 && !name.StartsWith('-') && !name.Contains(" - ")
        && !name.Contains("NONE", StringComparison.OrdinalIgnoreCase) && SpidParser.ParseForm(name).EditorId is not null;

    /// <summary>EditorID when it is unambiguous, else FormID and plugin.</summary>
    public static string NameOf(OutfitRecord outfit, GameWorld world) =>
        outfit.EditorId is { Length: > 0 } id && IsSafe(id) && world.Find(id)?.Key == outfit.Key ? id : $"0x{outfit.Key.ID:X}~{outfit.Key.ModKey.FileName}";

    public static string Write(OutfitRecord outfit, GameWorld world, Target target, bool? female, bool unnamedOnly, double percent)
    {
        string traits = string.Join('/', new[] { female switch { true => "F", false => "M", _ => null }, unnamedOnly ? "-U" : null }.Where(t => t is not null));
        return $"Outfit = {NameOf(outfit, world)}|{Or(target.Strings)}|{Or(target.Forms)}|NONE|{Or(traits)}|NONE|{SpidText.Percent(percent)}";

        static string Or(string text) => text.Length == 0 ? "NONE" : text;
    }

    public static SpidEntry Parse(string text) => SpidParser.Parse(OutputMod.FirstFile, OutputMod.Name, "", text).Entries.Single();
}
