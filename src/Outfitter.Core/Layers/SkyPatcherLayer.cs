using System.Globalization;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core.World;
using TemplateFlag = Mutagen.Bethesda.Skyrim.NpcConfiguration.TemplateFlag;

namespace Outfitter.Core.Layers;

/// <summary>
/// Applies the SkyPatcher lines that change what NPCs wear, or what SPID filters look at
/// (keywords, factions, race, class, voice, name, level). Its other operations are left out.
/// </summary>
internal sealed class SkyPatcherLayer(LayeredWorld layered)
{
    private const string By = "SkyPatcher";

    private static readonly HashSet<string> Relevant =
        ["outfitdefault", "outfitsleep", "forceequip", "keywordstoadd", "keywordstoremove", "factionstoadd", "factionstoremove", "race", "class", "voicetype", "fullname", "skin",
         "calclevelmin", "calclevelmax", "setpclevelmult", "removetemplateflags"];

    private readonly GameWorld _world = layered.World;
    private readonly Dictionary<FormKey, SkyLine> _outfitSetter = [];

    public void Apply(IReadOnlyList<SkyLine> lines)
    {
        // NPC lines filter on the keywords race lines add, whatever their folders' order.
        foreach (var line in lines.Where(l => l.Category == SkyCategory.Race)) ApplyRace(line);
        foreach (var line in lines.Where(l => l.Category != SkyCategory.Race))
        {
            if (line.Category == SkyCategory.Outfit) ApplyOutfit(line);
            else if (line.Parts.Any(p => Relevant.Contains(p.Key))) ApplyNpc(line);
        }
    }

    private void ApplyRace(SkyLine line)
    {
        var tests = new List<Func<RaceRecord, bool>>();
        foreach (var (key, value) in line.Parts.Where(p => p.Key.StartsWith("filterby", StringComparison.Ordinal)))
        {
            switch (key[8..])
            {
                case "races":
                    var races = Forms(line, value);
                    tests.Add(r => races.Contains(r.Key));
                    break;
                case "malemodelcontains":
                    var parts = Pieces(value).ToList();
                    tests.Add(r => parts.All(p => r.Skeleton?.Contains(p, StringComparison.OrdinalIgnoreCase) == true));
                    break;
                case "modnames":
                    var mods = ModNames(line, value);
                    tests.Add(r => mods.Contains(r.Key.ModKey.FileName));
                    break;
                default:
                    return;
            }
        }
        if (tests.Count == 0) return;
        var add = ResolveAll(line, "keywordstoadd");
        var remove = ResolveAll(line, "keywordstoremove");
        // "text~keyword": the keyword, for races with none whose EditorID holds the text.
        var unless = line["keywordtoaddifkeywordseiddoesnotcontain"]?.Split('~', 2, StringSplitOptions.TrimEntries);
        FormKey fallback = unless is [_, var name] && Resolve(line, name, FormKind.Keyword, out var found) ? found : default;
        if (add.Count + remove.Count == 0 && fallback.IsNull) return;

        foreach (var race in layered.Races.Values.Where(r => tests.TrueForAll(t => t(r))).ToList())
        {
            line.Matched++;
            var keywords = race.Keywords.Except(remove).Union(add).ToList();
            if (!fallback.IsNull && !keywords.Any(k => _world.Find(k)?.EditorId?.Contains(unless![0], StringComparison.OrdinalIgnoreCase) == true)) keywords.Add(fallback);
            layered.Races[race.Key] = race with { Keywords = [.. keywords] };
        }
    }

    /// <summary>"setPcLevelMult=false=40" ties an NPC to the middle of its level range, or to the number when it has none.</summary>
    private static NpcRecord Level(SkyLine line, NpcRecord npc)
    {
        int loaded = npc.LevelFor(1);  // no save is loaded yet, so the player is at level 1
        if (Number(line["calclevelmin"]) is { } min) npc = npc with { MinLevel = min };
        if (Number(line["calclevelmax"]) is { } max) npc = npc with { MaxLevel = max };
        if (line["setpclevelmult"]?.Split('=') is [var follows, .. var rest] && follows.Trim().Equals("false", StringComparison.OrdinalIgnoreCase) && npc.LevelMult > 0)
        {
            int level = npc is { MinLevel: > 0, MaxLevel: > 0 } ? (npc.MinLevel + npc.MaxLevel) / 2 : Number(rest.FirstOrDefault()) ?? npc.MinLevel;
            npc = npc with { LevelMult = 0, Level = level, SkillLevel = loaded };
        }
        return npc;

        static int? Number(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number) ? number : null;
    }

    private void ApplyNpc(SkyLine line)
    {
        if (MatchNpcs(line) is not { } matched) return;
        FormKey outfit = default, sleep = default;
        bool setsOutfit = line["outfitdefault"] is { } text && Resolve(line, text, FormKind.Outfit, out outfit);
        bool setsSleep = line["outfitsleep"] is { } sleepText && Resolve(line, sleepText, FormKind.Outfit, out sleep);
        var addKeywords = ResolveAll(line, "keywordstoadd");
        var removeKeywords = ResolveAll(line, "keywordstoremove");
        var addFactions = ResolveAll(line, "factionstoadd");
        var removeFactions = ResolveAll(line, "factionstoremove");
        FormKey? race = Single(line, "race", FormKind.Race), @class = Single(line, "class", FormKind.Class);
        FormKey? voice = Single(line, "voicetype", FormKind.VoiceType), skin = Single(line, "skin", FormKind.Armor);
        string? name = line["fullname"]?.Trim('~');
        string where = $"{line.File}:{line.Number}";

        foreach (var key in matched)
        {
            var npc = layered.Npcs[key];
            line.Matched++;
            if (setsOutfit)
            {
                if (_outfitSetter.TryGetValue(key, out var earlier) && npc.Outfit != outfit) earlier.Overridden++;
                _outfitSetter[key] = line;
                layered.Add(npc, new(By, line.Mod, where, "changes to", outfit));
                npc = npc with { Outfit = outfit };
            }
            if (setsSleep) npc = npc with { SleepOutfit = sleep };
            if (line["forceequip"] is { } forced) layered.Add(npc, new(By, line.Mod, where, "also makes the NPC wear " + forced, npc.Outfit));
            if (addKeywords.Count + removeKeywords.Count > 0) npc = npc with { Keywords = [.. npc.Keywords.Except(removeKeywords).Union(addKeywords)] };
            if (addFactions.Count + removeFactions.Count > 0) npc = npc with { Factions = [.. npc.Factions.Except(removeFactions).Union(addFactions)] };
            if (race is { } r) npc = npc with { Race = r };
            if (@class is { } c) npc = npc with { Class = c };
            if (voice is { } v) npc = npc with { Voice = v };
            if (skin is { } s) npc = npc with { Skin = s };
            if (name is not null) npc = npc with { Name = name };
            npc = Level(line, npc);
            foreach (var flag in Pieces(line["removetemplateflags"]))
                if (Enum.TryParse<TemplateFlag>(flag, ignoreCase: true, out var template)) npc = npc with { TemplateFlags = npc.TemplateFlags & ~template };
            layered.Npcs[key] = npc;
        }
        if (line.Matched == 0 && line.AboutOutfits && line.Problems.Count == 0) line.Problems.Add("matches no NPC");
    }

    private void ApplyOutfit(SkyLine line)
    {
        IEnumerable<OutfitRecord> matched = layered.Outfits.Values;
        if (line["filterbyoutfits"] is { } filter)
            matched = Pieces(filter).Select(p => Resolve(line, p, FormKind.Outfit, out var key) ? layered.Outfits.GetValueOrDefault(key) : null).OfType<OutfitRecord>();
        if (line["filterbymodnames"] is { } mods)
        {
            var names = ModNames(line, mods);
            matched = matched.Where(o => names.Contains(o.Key.ModKey.FileName));
        }
        bool clear = line["clear"]?.Equals("true", StringComparison.OrdinalIgnoreCase) == true;
        var add = Items(line, "formstoadd");
        var remove = Items(line, "formstoremove");
        var replace = Pieces(line["formstoreplace"]).Select(p => p.Split('~')).Where(p => p.Length == 2)
            .Select(p => (From: Resolve(line, p[0], null, out var from) ? from : default, To: Resolve(line, p[1], null, out var to) ? to : default))
            .Where(p => !p.From.IsNull && !p.To.IsNull).ToList();

        foreach (var outfit in matched.ToList())
        {
            line.Matched++;
            var items = clear ? [] : outfit.Items.Where(i => !remove.Contains(i)).ToList();
            for (int i = 0; i < items.Count; i++)
            {
                foreach (var (from, to) in replace)
                    if (items[i] == from) items[i] = to;
            }
            items.AddRange(add);
            layered.Outfits[outfit.Key] = outfit with { Items = [.. items] };
            layered.Add(outfit.Key, new(By, line.Mod, $"{line.File}:{line.Number}", clear ? "replaces the content" : "changes the content", outfit.Key));
        }
        if (line.Matched == 0 && line.Problems.Count == 0) line.Problems.Add("matches no outfit");
    }

    /// <summary>The NPC records a line is about, or null when it names none that exist or uses a filter unknown here.</summary>
    private List<FormKey>? MatchNpcs(SkyLine line)
    {
        IEnumerable<NpcRecord>? candidates = null;
        var tests = new List<Func<NpcRecord, bool>>();
        foreach (var (key, value) in line.Parts)
        {
            if (!key.StartsWith("filterby", StringComparison.Ordinal)) continue;
            string filter = key[8..];
            switch (filter)
            {
                case "npcs":
                    candidates = Pieces(value).Select(p => Resolve(line, p, FormKind.Npc, out var npc) ? layered.Npcs.GetValueOrDefault(npc) : null).OfType<NpcRecord>().ToList();
                    break;
                case "npcsexcluded":
                    var not = Forms(line, value);
                    tests.Add(n => !not.Contains(n.Key));
                    break;
                case "keywords" or "keywordsor" or "keywordsexcluded":
                    tests.Add(ListTest(filter, Forms(line, value), n => n.Keywords.Concat(layered.Races.GetValueOrDefault(n.Race)?.Keywords ?? [])));
                    break;
                case "factions" or "factionsor" or "factionsexcluded":
                    tests.Add(ListTest(filter, Forms(line, value), n => n.Factions.Concat(n.DormantFactions)));
                    break;
                case "races":
                    var races = Forms(line, value);
                    tests.Add(n => races.Contains(n.Race));
                    break;
                case "gender":
                    bool female = value.Equals("female", StringComparison.OrdinalIgnoreCase);
                    tests.Add(n => n.Female == female);
                    break;
                case "editoridcontains":
                    var all = Pieces(value).ToList();
                    tests.Add(n => all.All(p => n.EditorId?.Contains(p, StringComparison.OrdinalIgnoreCase) == true));
                    break;
                case "editoridcontainsor":
                    var any = Pieces(value).ToList();
                    tests.Add(n => any.Any(p => n.EditorId?.Contains(p, StringComparison.OrdinalIgnoreCase) == true));
                    break;
                case "editoridcontainsexcluded":
                    var none = Pieces(value).ToList();
                    tests.Add(n => !none.Any(p => n.EditorId?.Contains(p, StringComparison.OrdinalIgnoreCase) == true));
                    break;
                case "modnames":
                    var mods = ModNames(line, value);
                    tests.Add(n => mods.Contains(n.Key.ModKey.FileName));
                    break;
                default:
                    line.Problems.Add($"uses '{key}', which Outfitter does not know: its effect is not computed");
                    return null;
            }
        }
        if (candidates is null && tests.Count == 0) return null;
        var matched = (candidates ?? layered.Npcs.Values).Where(n => tests.TrueForAll(t => t(n))).Select(n => n.Key).Distinct().ToList();
        return matched;
    }

    private static Func<NpcRecord, bool> ListTest(string filter, HashSet<FormKey> forms, Func<NpcRecord, IEnumerable<FormKey>> of)
    {
        if (filter.EndsWith("excluded", StringComparison.Ordinal)) return n => !of(n).Any(forms.Contains);
        if (filter.EndsWith("or", StringComparison.Ordinal)) return n => of(n).Any(forms.Contains);
        return n => forms.Count > 0 && forms.IsSubsetOf(of(n));
    }

    private static IEnumerable<string> Pieces(string? value) =>
        (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    private HashSet<string> ModNames(SkyLine line, string value)
    {
        var names = Pieces(value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
            if (!_world.HasPlugin(name)) line.Problems.Add($"names {name}, which is not in the load order");
        return names;
    }

    private HashSet<FormKey> Forms(SkyLine line, string value) =>
        Pieces(value).Select(p => Resolve(line, p, null, out var key) ? key : FormKey.Null).Where(k => !k.IsNull).ToHashSet();

    private HashSet<FormKey> ResolveAll(SkyLine line, string key) => line[key] is { } value ? Forms(line, value) : [];

    private FormKey? Single(SkyLine line, string key, FormKind kind) => line[key] is { } value && Resolve(line, value, kind, out var form) ? form : null;

    /// <summary>Outfit items; "~level~count" may follow each.</summary>
    private List<FormKey> Items(SkyLine line, string key) =>
        Pieces(line[key]).Select(p => p.Split('~')[0].Trim()).Select(p => Resolve(line, p, null, out var item) ? item : FormKey.Null).Where(k => !k.IsNull).ToList();

    private bool Resolve(SkyLine line, string text, FormKind? kind, out FormKey key)
    {
        key = default;
        text = text.Trim();
        if (text is "null" or "none" or "NULL" or "NONE") return true;
        int pipe = text.IndexOf('|');
        FormInfo? form;
        if (pipe >= 0)
        {
            string plugin = text[..pipe].Trim(), digits = text[(pipe + 1)..].Trim();
            if (digits.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) digits = digits[2..];
            int equals = digits.IndexOf('=');
            if (equals >= 0) digits = digits[..equals];
            if (!uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)) return Problem($"'{text}' is not a form");
            if (_world.KeyOf(plugin, id) is not { } found) return Problem($"needs {plugin}, which is not in the load order");
            form = _world.Find(found);
            if (form is null && kind is null)
            {
                key = found;  // a record type Outfitter does not index
                return true;
            }
        }
        else
        {
            form = _world.Find(text);
        }
        if (form is null) return Problem($"'{text}' does not exist");
        if (kind is { } wanted && form.Kind != wanted) return Problem($"'{text}' is a {form.Kind}, not a {wanted}");
        key = form.Key;
        return true;

        bool Problem(string problem)
        {
            if (!line.Problems.Contains(problem)) line.Problems.Add(problem);
            return false;
        }
    }
}
