using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;
using Outfitter.Core.World;

namespace Outfitter.App.ViewModels;

/// <summary>A step that decides an NPC's own outfit, before SPID.</summary>
public sealed record StepRow(string By, string Mod, string What, string Outfit);

/// <summary>One NPC, and everything that decides what it wears.</summary>
public sealed partial class NpcsViewModel(MainViewModel main) : ObservableObject
{
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private IReadOnlyList<NpcRecord> _results = [];
    [ObservableProperty] private NpcRecord? _selected;
    [ObservableProperty] private NpcReport? _report;
    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private IReadOnlyList<StepRow> _steps = [];
    [ObservableProperty] private IReadOnlyList<GroupOutfit> _wears = [];
    [ObservableProperty] private NpcRule? _rule;
    [ObservableProperty] private GroupOutfit? _worn;

    async partial void OnSearchChanged(string value)
    {
        await Task.Delay(250);
        if (value != Search || main.Analysis is not { } analysis) return;
        string text = value.Trim();
        var results = text.Length < 2 ? [] : await Task.Run(() => NpcReport.Search(analysis, text, 200));
        if (value != Search) return;
        Results = results;
        Selected = results.FirstOrDefault();
    }

    async partial void OnSelectedChanged(NpcRecord? value)
    {
        await RefreshAsync();
        // What it wears most of the time, at once.
        if (value is not null && value == Selected) Worn = Wears.FirstOrDefault();
    }

    partial void OnRuleChanged(NpcRule? value)
    {
        if (value is not null) main.Show(value.Line, Selected);
    }

    partial void OnWornChanged(GroupOutfit? value)
    {
        if (value is null) return;
        if (value.Lines is { Count: > 0 } lines) main.Show(lines[0].Line, Selected);
        else main.ShowOutfit(value.Outfit, Selected);
    }

    public async void Refresh() => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (main.Analysis is not { } analysis) return;
        if (Selected is not { } npc)
        {
            (Report, Title, Summary, Steps, Wears) = (null, "", "", [], []);
            return;
        }
        var (report, wears) = await Task.Run(() =>
        {
            var members = analysis.Population.OfRoot(npc.Key);
            return members.Any() ? (NpcReport.For(analysis, npc.Key), GroupReport.For(analysis, npc.ToString(), members)) : (null, null);
        });
        if (npc != Selected || !ReferenceEquals(analysis, main.Analysis)) return;
        Title = npc.ToString();
        if (report is null || wears is null)
        {
            (Report, Summary, Steps, Wears) = (null, "It does not turn up at this player level.", [], []);
            return;
        }
        var world = analysis.Setup.World;
        Report = report;
        Steps = [.. report.Defaults.SelectMany(d => d.Steps.Select((s, i) => new StepRow(
            i > 0 || report.Defaults.Count == 1 ? s.By : $"{s.By} ({d.Source.EditorId}, {d.Percent:0.#} %)", s.Mod ?? s.Where, s.What, world.Describe(s.Outfit))))];
        Wears = [.. wears.Distributed.Concat(wears.Defaults).OrderByDescending(o => o.Percent)];
        Summary = $"{npc.Key}, {(report.Placed > 0 ? (report.Placed == 1 ? "placed once" : $"placed {report.Placed:N0} times") : "not placed: quests, lists or scripts bring it")}. "
                  + (report.Picks.Count > 1 ? $"The game picks one of {report.Picks.Count} NPCs for it. " : "")
                  + (report.Rules.Count == 0 ? "No line hands it an outfit."
                      : report.KeepsSpidOut is { } tool ? $"{tool} changed its outfit, and SPID never dresses such an NPC: the lines below have no effect on it." : $"{report.Rules.Count} lines may dress it; it keeps its own outfit {report.KeepsDefault:0.#} % of the time.");
    }

    [RelayCommand]
    private void AddOutfit()
    {
        if (Selected is { } npc && main.Analysis is { } analysis) main.AskForOutfit?.Invoke(Target.Of(npc, analysis.Population));
    }
}
