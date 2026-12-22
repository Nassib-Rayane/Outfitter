using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core;
using Outfitter.View3D;
using Outfitter.View3D.Drawing;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;
using Outfitter.Core.InGame;
using Stt.Vfs;

namespace Outfitter.Cli;

internal static class Program
{
    private static readonly Option<string> Mo2 = new("--mo2") { Description = "MO2 folder (default: the one the window uses)", DefaultValueFactory = _ => Settings.Load().FindMo2() ?? "", Recursive = true };
    private static readonly Option<string?> Profile = new("--profile") { Description = "MO2 profile (default: the selected one)", Recursive = true };

    private static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.OutputEncoding = Encoding.UTF8;

        var load = new Command("load", "Read the setup and say what was found");
        load.SetAction(r => Load(r) is null ? 1 : 0);

        var level = new Option<int>("--level") { Description = "Player level", DefaultValueFactory = _ => 30 };
        var state = new Option<string?>("--state") { Description = "Only lines in this state (Works, Weakened, NoEffect, OtherLevel, Broken, Optional, Off, All)" };
        var scan = new Command("scan", "List what every line that hands out an outfit really does") { level, state };
        scan.SetAction(r => Scan(r, r.GetValue(level), r.GetValue(state)));

        var who = new Argument<string>("npc") { Description = "Name, EditorID or FormID (0123AB:Plugin.esp)" };
        var all = new Option<bool>("--all") { Description = "Every line that may dress it, not just the first ones" };
        var explain = new Command("explain", "Say what an NPC wears and why; several NPCs are separated by ';'") { who, level, all };
        explain.SetAction(r => Explain(r, r.GetValue(level), r.GetValue(who)!, r.GetValue(all)));

        var search = new Command("search", "List the NPCs whose name or EditorID contains a text") { who, level };
        search.SetAction(r => Search(r, r.GetValue(level), r.GetValue(who)!));

        var file = new Option<string?>("--session") { Description = "Probe session file (default: the last one)" };
        var verify = new Command("verify", "Compare the predictions with what OutfitterProbe saw in game") { level, file };
        var layersOnly = new Option<bool>("--layers") { Description = "Only what plugins, Dynamic NPCs and SkyPatcher do" };
        verify.Options.Add(layersOnly);
        verify.SetAction(r => r.GetValue(layersOnly) ? VerifyLayers(r, r.GetValue(file)) : Verify(r, r.GetValue(level), r.GetValue(file)));

        var outfit = new Argument<string>("outfit") { Description = "EditorID or FormID of the outfit" };
        var to = new Argument<string>("to") { Description = "A group (\"Bandits\"), or an NPC" };
        var share = new Option<double>("--share") { Description = "Percent of them that should wear it", DefaultValueFactory = _ => 100 };
        var sex = new Option<string?>("--sex") { Description = "female or male" };
        var last = new Option<bool>("--last") { Description = "Only for NPCs no other line dresses" };
        var give = new Command("give", $"Give an outfit to NPCs, in the MO2 mod '{OutputMod.Name}'") { outfit, to, share, sex, last, level };
        give.SetAction(r => Give(r, r.GetValue(level), r.GetValue(outfit)!, r.GetValue(to)!, r.GetValue(share), r.GetValue(sex), r.GetValue(last) ? LinePlace.Last : LinePlace.First));

        var line = new Argument<string>("line") { Description = "File_DISTR.ini:number, as scan lists it" };
        var chance = new Argument<string>("chance") { Description = "The new chance in percent, or off" };
        var set = new Command("chance", $"Change the chance of a line, in the MO2 mod '{OutputMod.Name}'") { line, chance, level };
        set.SetAction(r => SetChance(r, r.GetValue(level), r.GetValue(line)!, r.GetValue(chance)!));

        var worn = new Argument<string>("outfit") { Description = "Outfit EditorID or FormKey" };
        var image = new Argument<string>("file") { Description = "PNG file to write" };
        var on = new Option<string?>("--on") { Description = "The NPC to put it on" };
        var turn = new Option<double>("--turn") { Description = "Degrees to turn around the NPC" };
        var draw = new Option<int>("--draw") { Description = "Another draw of its leveled lists" };
        var render = new Command("render", "Draw an outfit as the game would show it") { worn, image, on, turn, draw, level };
        render.SetAction(r => Render(r, r.GetValue(worn)!, r.GetValue(image)!, r.GetValue(on), r.GetValue(turn), r.GetValue(draw), r.GetValue(level)));

        var changes = new Command("changes", "List what was changed");
        changes.SetAction(Changes);
        var undo = new Command("undo", "Take the last change back");
        undo.SetAction(Undo);

        var root = new RootCommand("Shows which outfits NPCs get, from which mod, and why.") { Mo2, Profile, load, scan, explain, search, verify, give, set, render, changes, undo };
        try
        {
            return root.Parse(args).Invoke(new() { EnableDefaultExceptionHandler = false });
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            return Fail(ex.Message);
        }
    }

    /// <summary>The analysis with the changes applied so far.</summary>
    private static OutfitAnalysis Analyze(ParseResult r, int level, Log log)
    {
        var setup = Setup.Load(r.GetValue(Mo2)!, r.GetValue(Profile), log);
        return new(new Populations(setup, level), OutputMod.Plan(setup.Output.Applied, setup.SpidFiles), log);
    }

    private static int Give(ParseResult r, int level, string outfitName, string to, double share, string? sex, LinePlace place)
    {
        var analysis = Analyze(r, level, new Log(Stopwatch.StartNew()));
        var world = analysis.Setup.World;
        var form = FormKey.TryFactory(outfitName, out var key) ? key : world.Find(outfitName)?.Key ?? default;
        if (!analysis.Setup.Layers.Outfits.TryGetValue(form, out var outfit)) return Fail($"No outfit is called '{outfitName}'.");
        var group = NpcGroup.Known.FirstOrDefault(g => g.Name.Equals(to, StringComparison.OrdinalIgnoreCase));
        var npc = group is null ? NpcReport.Search(analysis, to, 1).FirstOrDefault() : null;
        if (group is null && npc is null) return Fail($"No group or NPC is called '{to}'.");
        var target = group is not null ? Target.Of(group) : Target.Of(npc!, analysis.Population);

        bool? female = sex?.ToLowerInvariant() switch { "female" => true, "male" => false, _ => null };
        string Line(double percent) => NewLine.Write(outfit, world, target, female, unnamedOnly: false, percent);
        var (npcs, unreachable, placed, open) = analysis.Try(NewLine.Parse(Line(100)), place);
        if (unreachable > 0) Console.WriteLine($"{unreachable:N0} of them cannot get it: SkyPatcher or Dynamic NPCs changed their outfit, and SPID leaves those NPCs alone.");
        if (npcs <= 0) return Fail("No NPC there can wear it.");
        double chance = open > 0 ? share / (open * 100) * 100 : 100;
        if (chance > 100) Console.WriteLine($"Earlier lines leave only {open * 100:0.#} % of them: {share} % is out of reach.");
        string text = Line(Math.Min(chance, 100));
        Console.WriteLine($"{target.Label}: {npcs:N0} NPCs{(placed ? " in the world" : " (none placed)")}, {open * 100:0.#} % still free.\n{text}");
        return Apply(analysis.Setup, analysis.Setup.Output.Applied.Add(new(text, place, $"{share:0.##} % of {target.Label}")));
    }

    private static int SetChance(ParseResult r, int level, string where, string chance)
    {
        var analysis = Analyze(r, level, new Log(Stopwatch.StartNew()));
        int colon = where.LastIndexOf(':');
        var line = analysis.Distributions.FirstOrDefault(d => d.SpidLine is not null && !d.Added && colon > 0 && d.File.Equals(where[..colon], StringComparison.OrdinalIgnoreCase) && where[(colon + 1)..] == d.Number.ToString());
        if (line is null) return Fail($"No outfit line at '{where}'.");
        double? percent = chance.Equals("off", StringComparison.OrdinalIgnoreCase) ? null : double.Parse(chance, CultureInfo.InvariantCulture);
        Console.WriteLine($"{line.Text}\n  was {line.Declared:0.##} %, now {(percent is { } p ? $"{p:0.##} %" : "off")}");
        return Apply(analysis.Setup, analysis.Setup.Output.Applied.Edit(analysis.Edit(line, percent)));
    }

    private static int Apply(Setup setup, ChangeSet changes)
    {
        var plan = setup.Output.Apply(changes, setup.SpidFiles);
        foreach (var file in plan.Files) Console.WriteLine($"Wrote {file.Name}{(file.CopiedFrom is { } mod ? $" (copy of the one in '{mod}')" : "")}");
        foreach (var lost in plan.Lost) Console.WriteLine($"Left out, no longer in {lost.File}: {lost.Text}");
        if (setup.OutputProblem() is { } problem) Console.WriteLine($"Note: {problem}.");
        return 0;
    }

    private static int Changes(ParseResult r)
    {
        var output = Output(r);
        foreach (var a in output.Applied.Added) Console.WriteLine($"added ({a.Place.ToString().ToLowerInvariant()}): {a.Text}  ; {a.Note}");
        foreach (var e in output.Applied.Edited) Console.WriteLine($"{(e.Percent is { } p ? $"chance {p:0.##} %" : "off")}: {e.File}: {e.Text}");
        if (output.Applied.IsEmpty) Console.WriteLine("Nothing is changed.");
        return 0;
    }

    private static OutputMod Output(ParseResult r)
    {
        string mods = Mo2Instance.Load(r.GetValue(Mo2)!).ModsPath;
        return new(mods, WorkFolder.HistoryOf(mods));
    }

    private static int Undo(ParseResult r) =>
        Output(r).Undo() ? Changes(r) : Fail("Nothing to undo.");

    private static int Render(ParseResult r, string outfitName, string file, string? on, double turn, int draw, int level)
    {
        var log = new Log(Stopwatch.StartNew());
        var setup = Setup.Load(r.GetValue(Mo2)!, r.GetValue(Profile), log);
        var outfit = FormKey.TryFactory(outfitName, out var key) ? key : setup.World.Find(outfitName)?.Key ?? default;
        var npc = on is null ? Wearers.Default(setup, female: true) : FormKey.TryFactory(on, out var who) ? setup.Layers.Npcs.GetValueOrDefault(who) : setup.World.Find(on) is { } form ? setup.Layers.Npcs.GetValueOrDefault(form.Key) : null;
        if (npc is null) return Fail($"No NPC is called '{on}'.");
        if (Wearers.Of(setup.Layers, npc, outfit, level) is not [var wearer, ..]) return Fail($"Nothing tells who '{on}' is in game: the list it is built on is empty.");
        var dressed = new Dresser(setup).Dress(outfit, wearer.Body, level, draw, 2048);
        log.Report($"{dressed.Scene.Parts.Count} shapes, {dressed.Scene.Triangles:N0} triangles on {wearer}.");
        const int Width = 800, Height = 1100;
        var large = new uint[Width * Height * 4];
        var camera = Camera.Whole(dressed.Scene, (float)Width / Height) with { Turn = (float)(turn * Math.PI / 180) };
        new Renderer().Draw(dressed.Scene, camera, Width * 2, Height * 2, large);
        var small = new uint[Width * Height];
        Renderer.Halve(large, Width * 2, Height * 2, small);
        File.WriteAllBytes(file, Png.Write(small, Width, Height, 0x2B2D31));
        log.Report($"Wrote {file}.");
        foreach (var piece in dressed.Pieces) Console.WriteLine($"  {piece.Name} [{piece.Mod?.Name}] {piece.Mod?.Page}{(piece.MeshMod is { } mod ? $", mesh from [{mod}]" : "")}{(piece.Problem is { } problem ? $": {problem}" : "")}");
        foreach (var problem in dressed.Problems) Console.WriteLine($"  ! {problem}");
        if (dressed.Note is { } note) Console.WriteLine(note);
        return 0;
    }

    private static int Fail(string message)
    {
        Console.WriteLine(message);
        return 1;
    }

    private static Setup? Load(ParseResult r)
    {
        var watch = Stopwatch.StartNew();
        var log = new Log(watch);
        var setup = Setup.Load(r.GetValue(Mo2)!, r.GetValue(Profile), log);
        log.Report($"{setup.SpidFiles.Count} SPID files, {setup.SpidFiles.Sum(f => f.Entries.Count):N0} lines read, {setup.SpidFiles.Sum(f => f.Rejected.Count)} rejected.");
        var layers = setup.Layers;
        log.Report($"Dynamic NPCs report of {layers.DynamicNpcs?.Written:g}: {layers.DynamicNpcs?.NpcCount} NPCs, {layers.DynamicNpcs?.OutfitCount} outfits.");
        var sky = layers.SkyLines.Where(l => l.AboutOutfits).ToList();
        log.Report($"SkyPatcher: {sky.Count} lines about outfits, {sky.Count(l => l.Problems.Count > 0)} with a problem.");
        foreach (var line in sky.Where(l => l.Problems.Count > 0).Take(40)) log.Report($"  {line.Mod}: {line.File}:{line.Number}: {string.Join("; ", line.Problems.Take(3))}");
        foreach (var (plugin, error) in setup.World.Failures) log.Report($"  {plugin}: {error}");
        return setup;
    }

    private static int Scan(ParseResult r, int level, string? state)
    {
        var watch = Stopwatch.StartNew();
        var log = new Log(watch);
        var analysis = Analyze(r, level, log);
        log.Report($"{analysis.Population.Count:N0} NPC variants, {analysis.Simulator.OutfitRules.Count:N0} outfit lines ({Enumerable.Range(0, analysis.Simulator.OutfitRules.Count).Count(analysis.Simulator.IsRandom)} hinge on random keywords).");
        foreach (var group in analysis.Distributions.GroupBy(d => (d.Tool, d.State)).OrderBy(g => g.Key)) Console.WriteLine($"{group.Key.Tool,-10} {group.Key.State,-9} {group.Count(),6:N0}");
        if (state is null) return 0;
        foreach (var d in analysis.Distributions.Where(d => state.Equals("All", StringComparison.OrdinalIgnoreCase) || d.State.ToString().Equals(state, StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine($"{d.Mod} | {d.File}:{d.Number} | {d.OutfitName} | {d.Declared:0.##} % -> {d.Planned:0.##} % -> {d.Real:0.##} % | {d.Placed:0} placed, {d.Records:0} records | {d.State} | {d.Reason}");
        return 0;
    }

    private static int Explain(ParseResult r, int level, string who, bool all)
    {
        var log = new Log(Stopwatch.StartNew());
        var analysis = Analyze(r, level, log);
        var found = who.Split(';').SelectMany(w => NpcReport.Search(analysis, w, 8)).ToList();
        if (found.Count == 0) Console.WriteLine($"No NPC is called '{who}'.");
        foreach (var npc in found)
        {
            var report = NpcReport.For(analysis, npc.Key);
            Console.WriteLine($"\n{npc} {npc.Key}, placed {report.Placed} times" + (npc.Template.IsNull ? "" : $", built on {analysis.Setup.World.Describe(npc.Template)} ({analysis.Setup.World.Npcs[npc.Key].TemplateFlags})"));
            foreach (var (name, percent) in report.Picks.Take(6)) Console.WriteLine($"  as {name} {percent:0.#} %");
            foreach (var (source, outfit, percent, steps) in report.Defaults.Take(4))
            {
                Console.WriteLine($"  Default outfit {percent:0.#} %: {analysis.Setup.World.Describe(outfit)} (from {source.EditorId})");
                foreach (var step in steps) Console.WriteLine($"     {step.By}: {step.Where} {step.What} {analysis.Setup.World.Describe(step.Outfit)}   [{step.Mod}]");
            }
            foreach (var rule in report.Rules.Take(all ? int.MaxValue : 25)) Console.WriteLine($"  {rule.Line.Declared,6:0.##} %  open {rule.Open,5:0.#} %  wins {rule.Wins,6:0.##} %  {rule.Line.OutfitName}   [{rule.Line.Mod}] {rule.Line.File}:{rule.Line.Number}");
            if (report.Rules.Count > 25 && !all) Console.WriteLine($"  ... {report.Rules.Count - 25} more lines");
            if (report.KeepsSpidOut is { } tool) Console.WriteLine($"  {tool} changed its outfit: SPID never dresses it");
            Console.WriteLine($"  Keeps the default outfit {report.KeepsDefault:0.##} %");
        }
        return 0;
    }

    private static int Search(ParseResult r, int level, string who)
    {
        var log = new Log(Stopwatch.StartNew());
        var analysis = Analyze(r, level, log);
        foreach (var text in who.Split(';'))
        {
            foreach (var npc in NpcReport.Search(analysis, text, 60))
            {
                var report = NpcReport.For(analysis, npc.Key);
                Console.WriteLine($"{npc.Key} | {npc.EditorId} | {npc.Name} | placed {report.Placed} | {report.Rules.Count} lines | keeps {report.KeepsDefault:0} % | level {npc.LevelFor(level)} | {analysis.Setup.World.Describe(report.Defaults[0].Outfit)}");
            }
        }
        return 0;
    }

    /// <summary>Differences before SPID, grouped by what the prediction rests on.</summary>
    private static int VerifyLayers(ParseResult r, string? file)
    {
        var log = new Log(Stopwatch.StartNew());
        var setup = Setup.Load(r.GetValue(Mo2)!, r.GetValue(Profile), log);
        file ??= ProbeSession.Files(setup.SkseLogFolder).First();
        var session = ProbeSession.Read(file);
        string Name(FormKey key) => setup.World.Describe(key);
        var layers = setup.Layers;

        var npcs = session.NpcOutfits.Where(p => layers.Npcs.TryGetValue(p.Key, out var npc) && npc.Outfit != p.Value && !GameComparison.TakesTemplateOutfit(npc)).ToList();
        Console.WriteLine($"NPC default outfits: {npcs.Count} differences of {session.NpcOutfits.Count}");
        foreach (var g in npcs.GroupBy(p => (Last: layers.StepsOf(layers.Npcs[p.Key]).LastOrDefault() is { } s ? $"{s.By} | {s.Mod} | {s.Where} | {s.What}" : "no step", Predicted: layers.Npcs[p.Key].Outfit, Seen: p.Value)).OrderByDescending(g => g.Count()))
            Console.WriteLine($"  x{g.Count(),-4} predicted {Name(g.Key.Predicted)}, seen {Name(g.Key.Seen)} | {g.Key.Last} | e.g. {layers.Npcs[g.First().Key]} {g.First().Key}");

        static string Diff(IEnumerable<FormKey> a, IEnumerable<FormKey> b, Func<FormKey, string> name)
        {
            var left = b.ToList();
            return string.Join(", ", a.Where(x => !left.Remove(x)).Select(name));
        }
        var outfits = session.OutfitItems.Where(p => layers.Outfits.TryGetValue(p.Key, out var o) && !o.Items.Order(ByText).SequenceEqual(p.Value.Order(ByText))).ToList();
        Console.WriteLine($"Outfit contents: {outfits.Count} differences of {session.OutfitItems.Count}");
        foreach (var g in outfits.GroupBy(p => (Missing: Diff(layers.Outfits[p.Key].Items, p.Value, Name), Extra: Diff(p.Value, layers.Outfits[p.Key].Items, Name))).OrderByDescending(g => g.Count()))
        {
            Console.WriteLine($"  x{g.Count(),-4} not in game: {g.Key.Missing} | only in game: {g.Key.Extra} | e.g. {Name(g.First().Key)} {g.First().Key}");
            foreach (var step in layers.StepsOf(g.First().Key)) Console.WriteLine($"         {step.By} | {step.Mod} | {step.Where} | {step.What}");
        }
        return 0;
    }

    private static readonly Comparer<FormKey> ByText = Comparer<FormKey>.Create((a, b) => string.CompareOrdinal(a.ToString(), b.ToString()));

    private static int Verify(ParseResult r, int level, string? file)
    {
        var log = new Log(Stopwatch.StartNew());
        var setup = Setup.Load(r.GetValue(Mo2)!, r.GetValue(Profile), log);
        file ??= ProbeSession.Files(setup.SkseLogFolder).FirstOrDefault();
        if (file is null)
        {
            Console.WriteLine("No session: play with the Outfitter Probe mod enabled first.");
            return 1;
        }
        var session = ProbeSession.Read(file);
        var analysis = new OutfitAnalysis(new Populations(setup, level), OutputMod.Plan(setup.Output.Applied, setup.SpidFiles), log);
        var spidLog = SpidLog.For(session, setup.SkseLogFolder);
        var c = GameComparison.Compare(analysis, session, spidLog is null ? null : SpidLog.Read(spidLog, setup.World));
        log.Report("Compared.");
        string Name(FormKey? key) => key is { IsNull: false } k ? setup.World.Describe(k) : "(their own outfit)";

        Console.WriteLine($"Session {session.Started:g}: {session.Met.Count} actors, {session.Actors.Count} looked at" + (spidLog is null ? "." : $", {c.FromSpidLog} in SPID's log."));
        if (setup.ChangedSince(session.Started)) Console.WriteLine(Setup.ChangedNote);
        Console.WriteLine($"\nDefault outfits: {c.NpcsCompared - c.WrongDefaults.Count:N0} of {c.NpcsCompared:N0} NPC records as predicted.");
        foreach (var (npc, predicted, seen) in c.WrongDefaults.Take(40)) Console.WriteLine($"  {setup.Layers.Npcs[npc]} {npc}: predicted {Name(predicted)}, seen {Name(seen)}");
        Console.WriteLine($"\nOutfit contents: {c.OutfitsCompared - c.WrongContents.Count:N0} of {c.OutfitsCompared:N0} as predicted.");
        foreach (var outfit in c.WrongContents.Take(25)) Console.WriteLine($"  {Name(outfit)}: predicted {string.Join(", ", setup.Layers.Outfits[outfit].Items.Select(i => Name(i)))} | seen {string.Join(", ", session.OutfitItems[outfit].Select(i => Name(i)))}");
        Console.WriteLine($"\nKeywords: {c.Keywords.Sum(k => k.Missing + k.Extra):N0} differences in {c.KeywordChecks:N0} checks.");
        foreach (var k in c.Keywords.OrderByDescending(k => k.Missing + k.Extra).Take(40)) Console.WriteLine($"  {k.Keyword}: expected on {k.Expected}, missing on {k.Missing}, unexpected on {k.Extra}, e.g. {k.Example.Name} [{Name(k.Example.Root)} -> {Name(k.Example.Pick)}]");
        Console.WriteLine($"\nActors: {c.ActorsCompared} compared, {c.Unknown.Count} unknown, {c.Surprises.Count} with an outfit predicted impossible.");
        foreach (var a in c.Unknown.GroupBy(a => (a.Root, a.Pick)).Take(15)) Console.WriteLine($"  unknown: {a.First().Name} [{Name(a.Key.Root)} -> {Name(a.Key.Pick)}] x{a.Count()}");
        foreach (var s in c.Surprises.GroupBy(s => (s.Actor.Root, s.Outfit)).Take(40)) Console.WriteLine($"  impossible: {s.First().Actor.Name} [{Name(s.Key.Root)} -> {Name(s.First().Actor.Pick)}] got {Name(s.Key.Outfit)} x{s.Count()}");
        Console.WriteLine("\nOutfit | expected | seen | chance of being that far off");
        foreach (var o in c.Outfits.Take(70)) Console.WriteLine($"  {Name(o.Outfit),-60} {o.Expected,7:0.0} {o.Seen,5} {o.Luck,8:P1}{(o.IsAccident ? "" : "  <-- not as predicted")}");
        return 0;
    }

    private sealed class Log(Stopwatch watch) : IProgress<string>
    {
        public void Report(string value) => Console.Error.WriteLine($"[{watch.Elapsed.TotalSeconds,5:0.0}s] {value}");
    }
}
