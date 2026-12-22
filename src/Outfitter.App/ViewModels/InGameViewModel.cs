using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;
using Outfitter.Core.InGame;

namespace Outfitter.App.ViewModels;

public sealed record SessionFile(string Path)
{
    public string Name { get; } = File.GetLastWriteTime(Path).ToString("g") + $" ({new FileInfo(Path).Length / 1048576.0:0.#} MB)";
}

/// <summary>An outfit in game against the prediction.</summary>
public sealed record OutfitVerdict(string Outfit, string? Mod, double Expected, int Seen, string Verdict);

/// <summary>Something seen in game that the prediction does not explain.</summary>
public sealed record Mismatch(string Kind, string Who, string Expected, string Seen);

/// <summary>Compares the predictions with what OutfitterProbe wrote down during a game.</summary>
public sealed partial class InGameViewModel(MainViewModel main) : ObservableObject
{
    [ObservableProperty] private IReadOnlyList<SessionFile> _sessions = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CompareCommand))] private SessionFile? _selected;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private IReadOnlyList<OutfitVerdict> _outfits = [];
    [ObservableProperty] private IReadOnlyList<Mismatch> _mismatches = [];
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CompareCommand))] private bool _comparing;

    public void Refresh()
    {
        if (main.Setup is not { } setup || Sessions.Count > 0) return;
        Sessions = [.. ProbeSession.Files(setup.SkseLogFolder).Select(f => new SessionFile(f))];
        Selected = Sessions.FirstOrDefault();
        if (Sessions.Count == 0) Summary = "No game was recorded yet. Enable the MO2 mod 'Outfitter Probe', play for a while, then come back here.";
    }

    [RelayCommand]
    private void Reload()
    {
        Sessions = [];
        Refresh();
    }

    private bool CanCompare => Selected is not null && !Comparing;

    [RelayCommand(CanExecute = nameof(CanCompare))]
    private async Task CompareAsync()
    {
        if (main.AppliedAnalysis is not { } analysis || Selected is not { } file) return;
        Comparing = true;
        Summary = "Comparing...";
        try
        {
            var setup = analysis.Setup;
            var (session, c, level) = await Task.Run(() =>
            {
                var read = ProbeSession.Read(file.Path);
                int at = read.PlayerLevel ?? analysis.Population.PlayerLevel ?? 1;
                // NPCs met depend on the player's level then, not on the one shown now.
                var then = at == analysis.Population.PlayerLevel ? analysis : new OutfitAnalysis(new Populations(setup, at), OutputMod.Plan(setup.Output.Applied, setup.SpidFiles));
                return (read, GameComparison.Compare(then, read, SpidLog.For(read, setup.SkseLogFolder) is { } log ? SpidLog.Read(log, setup.World) : null), at);
            });
            string Name(FormKey? key) => key is { IsNull: false } k ? setup.World.Describe(k) : "Their own outfit";
            Outfits = [.. c.Outfits.Where(o => o.Expected >= 0.5 || o.Seen > 0).Select(o => new OutfitVerdict(Name(o.Outfit), o.Outfit.IsNull ? null : setup.World.ModOf(o.Outfit.ModKey.FileName), o.Expected, o.Seen, Judge(o)))];
            Mismatches =
            [
                .. c.Surprises.GroupBy(s => (s.Actor.Root, s.Outfit)).Select(g => new Mismatch("Unexpected outfit", Who(g.First().Actor, g.Count()), "an outfit of a line that targets it", Name(g.Key.Outfit))),
                .. c.Keywords.Select(k => new Mismatch("Keyword", $"{k.Keyword}, e.g. {k.Example.Name}", $"on {k.Expected} NPCs", $"missing on {k.Missing}, unexpected on {k.Extra}")),
                .. c.WrongDefaults.Select(d => new Mismatch("Own outfit", setup.Layers.Npcs[d.Npc].ToString(), Name(d.Predicted), Name(d.Seen))),
                .. c.WrongContents.Select(o => new Mismatch("Outfit content", Name(o), string.Join(", ", setup.Layers.Outfits[o].Items.Select(i => Name(i))), string.Join(", ", session.OutfitItems[o].Select(i => Name(i))))),
                .. c.Unknown.GroupBy(a => (a.Root, a.Pick)).Select(g => new Mismatch("Unknown NPC", Who(g.First(), g.Count()), "", "")),
            ];
            Summary = $"Game of {session.Started:g}, player level {level}. {c.ActorsCompared:N0} NPCs met, {c.Surprises.Count:N0} of them in an outfit predicted impossible. "
                      + $"Own outfits: {c.NpcsCompared - c.WrongDefaults.Count:N0} of {c.NpcsCompared:N0} NPC records as predicted. Outfit contents: {c.OutfitsCompared - c.WrongContents.Count:N0} of {c.OutfitsCompared:N0}. "
                      + $"Keywords: {c.Keywords.Sum(k => k.Missing + k.Extra):N0} differences in {c.KeywordChecks:N0} checks."
                      + (setup.ChangedSince(session.Started) ? $"\n{Setup.ChangedNote}" : "");
        }
        catch (Exception ex) when (ex is IOException or FormatException or KeyNotFoundException)
        {
            Summary = $"Could not read this file: {ex.Message}";
        }
        finally
        {
            Comparing = false;
        }

        string Who(MetActor actor, int count) => $"{actor.Name} [{main.Setup!.World.Describe(actor.Root)}]" + (count > 1 ? $" x{count}" : "");
    }

    private static string Judge(OutfitCount o) =>
        o.IsAccident ? o.Seen == 0 ? "never seen, within chance" : "as predicted" : o.Seen > o.Expected ? "more than predicted" : "less than predicted";
}
