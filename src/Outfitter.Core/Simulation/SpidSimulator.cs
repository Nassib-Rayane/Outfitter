using Mutagen.Bethesda.Plugins;
using Outfitter.Core.Layers;
using Outfitter.Core.Spid;
using Outfitter.Core.World;

namespace Outfitter.Core.Simulation;

/// <summary>What one outfit line comes to over a set of NPCs. Every figure is a weighted number of NPCs.</summary>
/// <param name="Matched">NPCs the line targets.</param>
/// <param name="Reached">Those no earlier line had dressed.</param>
/// <param name="Won">Those it dresses.</param>
/// <param name="Alone">Those it would dress if its mod were the only one handing outfits out.</param>
public readonly record struct RuleShare(double Matched, double Reached, double Won, double Alone)
{
    public static RuleShare operator +(RuleShare a, RuleShare b) => new(a.Matched + b.Matched, a.Reached + b.Reached, a.Won + b.Won, a.Alone + b.Alone);
    public static RuleShare operator /(RuleShare a, double n) => new(a.Matched / n, a.Reached / n, a.Won / n, a.Alone / n);

    /// <summary>The share its author planned: its chance, less what the mod's own earlier lines take.</summary>
    public double PlannedChance => Matched > 0 ? Alone / Matched : 0;

    /// <summary>Share of the NPCs it targets that end up in this outfit.</summary>
    public double RealChance => Matched > 0 ? Won / Matched : 0;

    /// <summary>Share of the NPCs it targets that no earlier line had already dressed.</summary>
    public double Open => Matched > 0 ? Reached / Matched : 0;
}

/// <summary>Who wears what over a set of NPCs.</summary>
public sealed class SimulationResult
{
    public required double Total { get; init; }

    /// <summary>By outfit line, in the order SPID tries them.</summary>
    public required RuleShare[] Rules { get; init; }

    /// <summary>NPCs no line dressed, by default outfit.</summary>
    public required IReadOnlyDictionary<FormKey, double> Defaults { get; init; }

    public double KeptDefault => Defaults.Values.Sum();
}

/// <summary>
/// Works out what SPID hands out. For each NPC the outfit lines are tried in order and the first
/// to pass wins, so a line's real share is its chance times the odds that nothing before it won.
/// That is computed exactly; only keywords handed out at random are drawn, over many fixed-seed
/// worlds, because several lines can hinge on the same draw.
/// </summary>
public sealed class SpidSimulator
{
    private const int Worlds = 64;

    /// <summary>One thing filters look at, with the NPCs that have it.</summary>
    private sealed class Slot(BitSet bits)
    {
        public BitSet Bits = bits;
        public bool Random;
    }

    private sealed record Compiled(SpidRule Rule, int Index, Slot[] All, Slot[] Not, Slot[] Match, Slot[] Any, Slot[] FormMatch, BitSet? Fixed, Slot[] Writes, Slot[] Excluded)
    {
        public IEnumerable<Slot> Reads => All.Concat(Not).Concat(Match).Concat(Any).Concat(FormMatch).Concat(Excluded);
        public bool Random;
    }

    private readonly Dictionary<string, Slot> _exact = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Slot> _contains = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FormKey, Slot> _forms = [];
    private readonly Dictionary<string, Slot> _plugins = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FormKey, List<FormKey>> _exclusive = [];
    private readonly Dictionary<string, List<string>> _exclusiveKeywords = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<FormKey, BitSet?> _wrongRace = [];
    private readonly LayeredWorld _layers;
    private readonly BitSet _none;

    private readonly List<Compiled> _earlier = [];
    private readonly Compiled[] _outfits;
    private readonly int[][] _byMod;
    private readonly string[] _keywordNames;

    public Population Population { get; }

    /// <summary>The outfit lines SPID keeps, in the order it tries them.</summary>
    public IReadOnlyList<SpidRule> OutfitRules { get; }

    public SpidSimulator(LayeredWorld layers, Population population, IReadOnlyList<SpidFile> files)
    {
        _layers = layers;
        Population = population;
        _none = new(population.Count);
        var world = layers.World;

        var rules = files.SelectMany(f => f.Entries)
            .Where(e => e.Family == SpidFamily.Normal && e.Type is SpidType.Keyword or SpidType.Faction or SpidType.Perk or SpidType.Spell or SpidType.Skin or SpidType.Outfit)
            .Select(e => SpidRule.Resolve(e, world)).Where(r => r.Broken is null).ToList();
        ReadGroups(files, world);

        OutfitRules = rules.Where(r => r.Entry.Type == SpidType.Outfit).ToList();
        var compiledOutfits = OutfitRules.Select((r, i) => Compile(r, i)).ToList();
        var keywords = rules.Where(r => r.Entry.Type == SpidType.Keyword).Select((r, i) => Compile(r, i)).ToList();
        _keywordNames = [.. keywords.Select(k => k.Rule.Keyword).Distinct(StringComparer.OrdinalIgnoreCase)];
        foreach (var name in _keywordNames) Exact(name);
        SpidType[] order = [SpidType.Faction, SpidType.Perk, SpidType.Spell, SpidType.Skin];
        var others = order.SelectMany(t => rules.Where(r => r.Entry.Type == t)).Select((r, i) => Compile(r, keywords.Count + i)).ToList();

        // Every filter is known by now, so each line can tell which ones its form answers to.
        _earlier.AddRange(ByDependency(keywords, world).Concat(others).Select(c => c with { Writes = Written(c.Rule) }).Where(c => c.Writes.Length > 0));
        foreach (var rule in _earlier) Settle(rule);
        foreach (var rule in compiledOutfits) rule.Random = rule.Reads.Any(s => s.Random);
        _outfits = [.. compiledOutfits];
        _byMod = [.. OutfitRules.Select((r, i) => (r.Line.Mod, Index: i)).GroupBy(r => r.Mod).Select(g => g.Select(r => r.Index).ToArray())];
    }

    /// <summary>Outfit lines whose NPCs depend on a keyword handed out at random.</summary>
    public bool IsRandom(int rule) => _outfits[rule].Random;

    // ---- Reading the lines ----

    private void ReadGroups(IReadOnlyList<SpidFile> files, GameWorld world)
    {
        foreach (var group in files.SelectMany(f => f.Groups).GroupBy(g => g.Name, StringComparer.Ordinal))
        {
            var names = new List<string>();
            var forms = new List<FormKey>();
            foreach (var text in group.SelectMany(g => g.Forms))
            {
                var info = text.EditorId is { } id ? world.Find(id) : null;
                if (info is null && text.Id is { } number && (text.Plugin is { } plugin ? world.KeyOf(plugin, number) : world.KeyOfRuntime(number)) is { } key) info = world.Find(key);
                if (info is null or { Kind: FormKind.Keyword })
                {
                    if ((info?.EditorId ?? text.EditorId) is { } name) names.Add(name);
                }
                else
                {
                    forms.Add(info.Key);
                }
            }
            foreach (var name in names)
            {
                if (!_exclusiveKeywords.TryGetValue(name, out var list)) _exclusiveKeywords[name] = list = [];
                list.AddRange(names.Where(n => !n.Equals(name, StringComparison.OrdinalIgnoreCase)));
            }
            foreach (var form in forms)
            {
                if (!_exclusive.TryGetValue(form, out var list)) _exclusive[form] = list = [];
                list.AddRange(forms.Where(f => f != form));
            }
        }
    }

    private Slot Exact(string text) => _exact.TryGetValue(text, out var slot) ? slot : _exact[text] = new(Population.Named(text));

    private Slot Containing(string text) => _contains.TryGetValue(text, out var slot) ? slot : _contains[text] = new(Population.Containing(text));

    private Slot Of(ResolvedFilter filter)
    {
        if (filter.Plugin is { } plugin) return _plugins.TryGetValue(plugin, out var slot) ? slot : _plugins[plugin] = new(Population.FromPlugin(plugin));
        return _forms.TryGetValue(filter.Form, out var form) ? form : _forms[filter.Form] = new(Population.Having(filter.Form));
    }

    private Compiled Compile(SpidRule rule, int index)
    {
        var e = rule.Entry;
        Slot[] excluded = e.Type == SpidType.Keyword
            ? [.. (_exclusiveKeywords.GetValueOrDefault(rule.Keyword) ?? []).Distinct(StringComparer.OrdinalIgnoreCase).Select(Exact)]
            : [.. (_exclusive.GetValueOrDefault(rule.Form) ?? []).Distinct().Select(f => Of(new(default, f, null)))];
        return new(rule, index,
            [.. e.Strings.All.Select(Exact), .. rule.All.Select(Of)],
            [.. e.Strings.Not.Select(Exact), .. rule.Not.Select(Of)],
            [.. e.Strings.Match.Select(Exact)],
            [.. e.Strings.Any.Select(Containing)],
            [.. rule.Match.Select(Of)],
            Fixed(e), [], excluded);
    }

    /// <summary>What the level and trait sections accept, or null when they say nothing.</summary>
    private BitSet? Fixed(SpidEntry e)
    {
        BitSet? bits = null;
        if (e.Levels.Actor is { } level) Keep(Population.AtLevel(level), true);
        foreach (var skill in e.Levels.Skills) Keep(Population.WithSkill(skill), true);
        if (e.Traits.Female is { } female) Keep(Population.Female, female);
        if (e.Traits.Unique is { } unique) Keep(Population.Unique, unique);
        if (e.Traits.Summonable is { } summonable) Keep(Population.Summonable, summonable);
        if (e.Traits.Child is { } child) Keep(Population.Child, child);
        if (e.Traits.Leveled is { } leveled) Keep(Population.Leveled, leveled);
        if (e.Traits.Teammate is { } teammate) Keep(Followers, teammate);
        if (e.Traits.StartsDead == true) Keep(_none, true);  // a property of placed corpses, not of NPC records
        return bits;

        void Keep(BitSet set, bool inside)
        {
            bits ??= new(Population.Count, full: true);
            if (inside) bits.And(set);
            else bits.AndNot(set);
        }
    }

    private BitSet? _followers;
    private BitSet Followers => _followers ??= _layers.World.KeyOf("Skyrim.esm", 0x5C84D) is { } faction ? Population.Having(faction) : _none;

    private Slot[] Written(SpidRule rule)
    {
        if (rule.Entry.Type != SpidType.Keyword)
        {
            return [.. _forms.Where(f => f.Key == rule.Form || Contains(f.Key, rule.Form, 0)).Select(f => f.Value)];
        }
        var slots = _contains.Where(c => rule.Keyword.Contains(c.Key, StringComparison.OrdinalIgnoreCase)).Select(c => c.Value).ToList();
        if (_exact.TryGetValue(rule.Keyword, out var exact)) slots.Add(exact);
        return [.. slots];

        bool Contains(FormKey list, FormKey form, int depth) =>
            depth < 8 && _layers.World.FormLists.TryGetValue(list, out var items) && items.Any(i => i == form || Contains(i, form, depth + 1));
    }

    /// <summary>
    /// SPID gives a keyword only after those its filters name, starting from the keywords that name
    /// the fewest. A mention that would close a circle is ignored. A "*text" filter counts as one
    /// keyword named, when any fits: SPID takes the first it finds, which cannot be foretold.
    /// Checked against the order SPID writes in its log.
    /// </summary>
    internal static List<string> KeywordOrder(IReadOnlyList<(string Keyword, StringFilters Filters)> lines, IReadOnlySet<string> gameKeywords)
    {
        var names = lines.Select(l => l.Keyword).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var position = names.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i, StringComparer.OrdinalIgnoreCase);
        var needs = names.Select(_ => new SortedSet<int>()).ToArray();
        var others = names.Select(_ => new HashSet<string>(StringComparer.OrdinalIgnoreCase)).ToArray();  // named, but handed out by no line
        var fits = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (keyword, filters) in lines)
        {
            int from = position[keyword];
            foreach (var text in filters.All.Concat(filters.Not).Concat(filters.Match))
            {
                if (!position.TryGetValue(text, out int to))
                {
                    if (gameKeywords.Contains(text)) others[from].Add(text);
                }
                else if (to != from && !Reaches(to, from)) needs[from].Add(to);
            }
            foreach (var text in filters.Any)
            {
                if (!fits.TryGetValue(text, out bool any)) fits[text] = any = names.Concat(gameKeywords).Any(k => k.Contains(text, StringComparison.OrdinalIgnoreCase));
                if (any) others[from].Add("*" + text);
            }
        }

        var order = new List<string>(names.Count);
        var done = new bool[names.Count];
        foreach (int i in Enumerable.Range(0, names.Count).OrderBy(i => needs[i].Count + others[i].Count)) Visit(i);
        return order;

        void Visit(int i)
        {
            if (done[i]) return;
            done[i] = true;
            foreach (int need in needs[i]) Visit(need);
            order.Add(names[i]);
        }

        bool Reaches(int from, int target)
        {
            var seen = new HashSet<int> { from };
            var open = new Stack<int>(seen);
            while (open.TryPop(out int i))
            {
                if (i == target) return true;
                foreach (int next in needs[i])
                    if (seen.Add(next)) open.Push(next);
            }
            return false;
        }
    }

    private static IEnumerable<Compiled> ByDependency(List<Compiled> keywords, GameWorld world)
    {
        var known = world.Forms.Values.Where(f => f.Kind == FormKind.Keyword && f.EditorId is not null).Select(f => f.EditorId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lines = keywords.ToLookup(k => k.Rule.Keyword, StringComparer.OrdinalIgnoreCase);
        return KeywordOrder(keywords.Select(k => (k.Rule.Keyword, k.Rule.Entry.Strings)).ToList(), known).SelectMany(name => lines[name]);
    }

    // ---- Computing ----

    /// <summary>
    /// Every keyword SPID hands out without any luck involved, with the NPCs that end up with it
    /// (some may have had it from the start).
    /// </summary>
    public IEnumerable<(string Keyword, BitSet Npcs)> CertainKeywords() =>
        _keywordNames.Select(name => (name, Slot: Exact(name))).Where(k => !k.Slot.Random).Select(k => (k.name, k.Slot.Bits));

    /// <summary>Gives a certain keyword (faction...) out for good; one that hinges on luck is left to each world.</summary>
    private void Settle(Compiled rule)
    {
        rule.Random = rule.Rule.Entry.Chance is > 0 and < 1 || rule.Reads.Any(s => s.Random);
        if (rule.Rule.Entry.Chance <= 0) return;
        if (rule.Random)
        {
            foreach (var slot in rule.Writes) slot.Random = true;
            return;
        }
        var matched = Matching(rule, s => s.Bits);
        foreach (var slot in rule.Writes) slot.Bits.Or(matched);
    }

    private BitSet Matching(Compiled rule, Func<Slot, BitSet> bits, BitSet? within = null)
    {
        var result = within?.Clone() ?? new BitSet(Population.Count, full: true);
        if (rule.Fixed is { } @fixed) result.And(@fixed);
        foreach (var slot in rule.All) result.And(bits(slot));
        foreach (var group in new[] { rule.Match, rule.Any, rule.FormMatch })
        {
            if (group.Length == 0) continue;
            if (group.Length == 1)
            {
                result.And(bits(group[0]));
                continue;
            }
            var union = bits(group[0]).Clone();
            for (int i = 1; i < group.Length; i++) union.Or(bits(group[i]));
            result.And(union);
        }
        foreach (var slot in rule.Not) result.AndNot(bits(slot));
        foreach (var slot in rule.Excluded) result.AndNot(bits(slot));
        return result;
    }

    /// <summary>What each filter sees in one draw of the random keywords.</summary>
    private Func<Slot, BitSet> Draw(int world, BitSet within)
    {
        var own = new Dictionary<Slot, BitSet>();
        foreach (var rule in _earlier.Where(r => r.Random))
        {
            var given = Matching(rule, Bits, within);
            double chance = rule.Rule.Entry.Chance;
            if (chance < 1)
            {
                foreach (int i in given.Indices())
                    if (Roll(world, rule.Index, i) >= chance) given[i] = false;
            }
            foreach (var slot in rule.Writes)
            {
                if (!own.TryGetValue(slot, out var bits)) own[slot] = bits = slot.Bits.Clone();
                bits.Or(given);
            }
        }
        return Bits;

        BitSet Bits(Slot slot) => slot.Random && own.TryGetValue(slot, out var bits) ? bits : slot.Bits;
    }

    /// <summary>A number in [0, 1) that depends on nothing but its arguments.</summary>
    private static double Roll(int world, int rule, int npc)
    {
        ulong x = ((ulong)world << 48) ^ ((ulong)rule << 28) ^ (ulong)npc;
        x += 0x9E3779B97F4A7C15;
        x = (x ^ (x >> 30)) * 0xBF58476D1CE4E5B9;
        x = (x ^ (x >> 27)) * 0x94D049BB133111EB;
        return ((x ^ (x >> 31)) >> 11) * (1.0 / (1UL << 53));
    }

    /// <summary>NPCs a line targets, whatever the lines before it do. With random keywords: those it may target.</summary>
    public BitSet Targets(int rule) => Targets(_outfits[rule]);

    /// <summary>NPCs a line that is in no file would target.</summary>
    public BitSet TargetsOf(SpidRule rule)
    {
        lock (_exact)
        {
            var compiled = Compile(rule, -1);
            compiled.Random = compiled.Reads.Any(s => s.Random);
            return Targets(compiled);
        }
    }

    private BitSet Targets(Compiled compiled)
    {
        if (!compiled.Random) return Matching(compiled, s => s.Bits);
        var all = new BitSet(Population.Count, full: true);
        var union = new BitSet(Population.Count);
        for (int w = 0; w < Worlds; w++) union.Or(Matching(compiled, Draw(w, all)));
        return union;
    }

    /// <summary>Why no NPC passes a line's filters: the first one nothing meets, or their combination.</summary>
    public string WhyNoTarget(int rule)
    {
        var compiled = _outfits[rule];
        var entry = compiled.Rule.Entry;
        foreach (var text in entry.Strings.All)
            if (!_exact[text].Bits.Any() && !_exact[text].Random) return $"nothing is called '{text}', and nothing hands out that keyword";
        foreach (var filter in compiled.Rule.All)
            if (!Of(filter).Bits.Any()) return $"no NPC has '{filter.Text}'";
        if (compiled.Match.Length > 0 && compiled.Match.All(s => !s.Bits.Any() && !s.Random)) return $"nothing is called {Names(entry.Strings.Match.Select(m => $"'{m}'"))}, and nothing hands out such a keyword";
        if (compiled.Any.Length > 0 && compiled.Any.All(s => !s.Bits.Any() && !s.Random)) return $"no name contains {Names(entry.Strings.Any.Select(m => $"'{m}'"))}";
        if (compiled.FormMatch.Length > 0 && compiled.FormMatch.All(s => !s.Bits.Any())) return $"no NPC has {Names(compiled.Rule.Match.Select(m => $"'{m.Text}'"))}";
        if (compiled.Fixed is { } @fixed && !@fixed.Any()) return "no NPC has the level or traits it asks for";
        return "no NPC meets all its filters at once";

        static string Names(IEnumerable<string> names)
        {
            var list = names.ToList();
            return string.Join(", ", list.Take(3)) + (list.Count > 3 ? $" or {list.Count - 3} more" : "");
        }
    }

    /// <summary>NPCs whose race one of the outfit's armors has no model for: SPID refuses the whole outfit for them.</summary>
    public BitSet? WrongRace(FormKey outfit)
    {
        lock (_wrongRace)
        {
            if (_wrongRace.TryGetValue(outfit, out var known)) return known;
            BitSet? wrong = null;
            foreach (var race in Population.Races)
            {
                if (_layers.CanWear(outfit, race)) continue;
                wrong = (wrong ?? new(Population.Count)).Or(Population.OfRace(race));
            }
            return _wrongRace[outfit] = wrong;
        }
    }

    /// <summary>Shares over <paramref name="within"/> (everyone when null), each NPC counting for its weight.</summary>
    public SimulationResult Run(double[] weights, BitSet? within = null, int draws = Worlds)
    {
        var scope = within?.Clone() ?? new BitSet(Population.Count, full: true);
        var dressed = scope.Clone().And(Population.HasOutfit);
        int worlds = _outfits.Any(o => o.Random) ? draws : 1;
        var totals = new RuleShare[_outfits.Length];
        var remaining = new double[Population.Count];
        object gate = new();

        // Lines that do not hinge on random keywords target the same NPCs in every world.
        var certain = new BitSet?[_outfits.Length];
        Parallel.For(0, _outfits.Length, i =>
        {
            if (_outfits[i].Random) return;
            var matched = Matching(_outfits[i], s => s.Bits, dressed);
            if (matched.Any()) certain[i] = Wearable(matched, i);
        });

        Parallel.For(0, worlds, w =>
        {
            var bits = worlds > 1 ? Draw(w, scope) : s => s.Bits;
            var open = new double[Population.Count];
            Array.Fill(open, 1);
            foreach (int i in Population.KeepsSpidOut.Indices()) open[i] = 0;
            var shares = new RuleShare[_outfits.Length];
            var targets = new BitSet?[_outfits.Length];
            for (int r = 0; r < _outfits.Length; r++)
            {
                var matched = _outfits[r].Random ? Wearable(Matching(_outfits[r], bits, dressed), r) : certain[r];
                if (matched is null) continue;
                targets[r] = matched;
                double chance = Math.Min(1, OutfitRules[r].Entry.Chance), count = 0, reached = 0;
                foreach (int i in matched.Indices())
                {
                    count += weights[i];
                    reached += weights[i] * open[i];
                    open[i] *= 1 - chance;
                }
                shares[r] = new(count, reached, reached * chance, 0);
            }
            var left = open;
            open = new double[Population.Count];
            Array.Fill(open, 1);
            foreach (var lines in _byMod)
            {
                foreach (int r in lines)
                {
                    if (targets[r] is not { } matched) continue;
                    double chance = Math.Min(1, OutfitRules[r].Entry.Chance), alone = 0;
                    foreach (int i in matched.Indices())
                    {
                        alone += weights[i] * open[i];
                        open[i] *= 1 - chance;
                    }
                    shares[r] = shares[r] with { Alone = alone * chance };
                }
                foreach (int r in lines)
                {
                    foreach (int i in targets[r]?.Indices() ?? []) open[i] = 1;
                }
            }
            lock (gate)
            {
                for (int r = 0; r < shares.Length; r++) totals[r] += shares[r];
                for (int i = 0; i < left.Length; i++) remaining[i] += left[i];
            }
        });

        var defaults = new Dictionary<FormKey, double>();
        double total = 0;
        foreach (int i in scope.Indices())
        {
            total += weights[i];
            var outfit = Population.Variants[i].Inventory.Outfit;
            defaults[outfit] = defaults.GetValueOrDefault(outfit) + weights[i] * (Population.KeepsSpidOut[i] ? 1 : remaining[i] / worlds);
        }
        return new SimulationResult
        {
            Total = total,
            Rules = [.. totals.Select(t => t / worlds)],
            Defaults = defaults,
        };

        BitSet Wearable(BitSet matched, int rule) => WrongRace(OutfitRules[rule].Form) is { } wrong ? matched.AndNot(wrong) : matched;
    }
}
