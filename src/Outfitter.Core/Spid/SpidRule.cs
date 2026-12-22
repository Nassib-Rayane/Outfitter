using Mutagen.Bethesda.Plugins;
using Outfitter.Core.World;

namespace Outfitter.Core.Spid;

/// <summary>A form filter with its forms looked up; a plugin name stands for all its NPCs.</summary>
public readonly record struct ResolvedFilter(FormText Text, FormKey Form, string? Plugin);

/// <summary>
/// A SPID line with the forms it names looked up, as SPID does once the game's data is loaded:
/// a line whose main form is missing is dropped, and so is one with a filter list none of whose
/// forms exist, or with a missing form in a "+" filter.
/// </summary>
public sealed class SpidRule
{
    public required SpidEntry Entry { get; init; }

    /// <summary>Null when SPID has nothing to distribute, or when it creates the keyword itself.</summary>
    public FormKey Form { get; private init; }

    /// <summary>For keywords: the name filters see.</summary>
    public string Keyword { get; private init; } = "";

    public IReadOnlyList<ResolvedFilter> All { get; private init; } = [];
    public IReadOnlyList<ResolvedFilter> Not { get; private init; } = [];
    public IReadOnlyList<ResolvedFilter> Match { get; private init; } = [];

    /// <summary>Why SPID drops the line, or null when it keeps it.</summary>
    public string? Broken { get; private init; }

    /// <summary>The plugin whose absence breaks the line, when that is the reason.</summary>
    public string? MissingPlugin { get; private init; }

    /// <summary>Filters SPID leaves out, and other surprises.</summary>
    public IReadOnlyList<string> Remarks { get; private init; } = [];

    public SpidLine Line => Entry.Line;

    public static SpidRule Resolve(SpidEntry entry, GameWorld world)
    {
        var remarks = new List<string>(entry.Remarks);
        string? broken = null, missing = null;

        FormKey form = default;
        string keyword = "";
        if (Lookup(entry.Form, world, out var found, out string problem, out string? absent))
        {
            form = found.Form;
            var kind = world.Find(form)?.Kind ?? FormKind.Other;
            if (entry.Type == SpidType.Keyword) keyword = world.Find(form)?.EditorId ?? "";
            if (Expected(entry.Type) is { } expected && kind != expected) broken = $"'{entry.Form}' is a {kind}, not a {expected}";
        }
        else if (entry.Type == SpidType.Keyword && entry.Form.EditorId is { } created)
        {
            keyword = created;  // SPID makes the missing keyword
        }
        else
        {
            broken = problem;
            missing = absent;
        }

        var all = List(entry.Forms.All, everyOne: true);
        var not = List(entry.Forms.Not, everyOne: false);
        var match = List(entry.Forms.Match, everyOne: false);
        var places = all.Concat(not).Concat(match).Where(f => world.Find(f.Form)?.Kind == FormKind.Location).Select(f => world.Describe(f.Form)).Distinct().ToList();
        if (places.Count > 0) remarks.Add($"it depends on where the NPC is ({string.Join(", ", places)}), which is not worked out here: the numbers may be wrong");
        return new SpidRule
        {
            Entry = entry, Form = form, Keyword = keyword, All = all, Not = not, Match = match, Broken = broken, MissingPlugin = missing, Remarks = remarks,
        };

        List<ResolvedFilter> List(IReadOnlyList<FormText> texts, bool everyOne)
        {
            var resolved = new List<ResolvedFilter>();
            var problems = new List<(string Text, string? Plugin)>();
            foreach (var text in texts)
            {
                if (Lookup(text, world, out var filter, out string why, out string? plugin)) resolved.Add(filter);
                else problems.Add((why, plugin));
            }
            if (problems.Count > 0 && (everyOne || resolved.Count == 0))
            {
                broken ??= $"filter {problems[0].Text}";
                missing ??= problems[0].Plugin;
            }
            else
            {
                remarks.AddRange(problems.Select(p => $"filter {p.Text}: SPID leaves it out"));
            }
            return resolved;
        }
    }

    private static FormKind? Expected(SpidType type) => type switch
    {
        SpidType.Outfit or SpidType.SleepOutfit => FormKind.Outfit,
        SpidType.Keyword => FormKind.Keyword,
        SpidType.Faction => FormKind.Faction,
        _ => null,
    };

    private static bool Lookup(FormText text, GameWorld world, out ResolvedFilter filter, out string problem, out string? missingPlugin)
    {
        filter = default;
        problem = "";
        missingPlugin = null;
        if (text.Plugin is { } plugin && !world.HasPlugin(plugin))
        {
            missingPlugin = plugin;
            problem = $"needs {plugin}, which is not in the load order";
            return false;
        }
        if (text.IsPluginOnly)
        {
            filter = new(text, default, text.Plugin);
            return true;
        }
        if (text.EditorId is { } editorId)
        {
            if (world.Find(editorId) is not { } named)
            {
                problem = $"'{editorId}' does not exist";
                return false;
            }
            filter = new(text, named.Key, null);
            return true;
        }
        var key = text.Plugin is { } p ? world.KeyOf(p, text.Id!.Value) : world.KeyOfRuntime(text.Id!.Value);
        if (key is not { } found || world.Find(found) is null)
        {
            problem = $"'{text}' does not exist";
            return false;
        }
        filter = new(text, found, null);
        return true;
    }
}
