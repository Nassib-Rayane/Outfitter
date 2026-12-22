using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;

namespace Outfitter.App.ViewModels;

/// <summary>A line with the share of NPCs it dresses, for the lists under an outfit.</summary>
public sealed record LineShare(Distribution Line, double Percent);

/// <summary>What the NPCs of a kind wear.</summary>
public sealed partial class GroupsViewModel(MainViewModel main) : ObservableObject
{
    public ObservableCollection<NpcGroup> Groups { get; } = [.. NpcGroup.Known];

    [ObservableProperty] private NpcGroup? _selected = NpcGroup.Known[0];
    [ObservableProperty] private int _sex;
    [ObservableProperty] private string _newGroup = "";
    [ObservableProperty] private GroupReport? _report;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private double _barMaximum = 100;
    [ObservableProperty] private GroupOutfit? _outfit;
    [ObservableProperty] private IReadOnlyList<LineShare> _lines = [];
    [ObservableProperty] private LineShare? _line;

    /// <summary>The one picked among their own outfits.</summary>
    [ObservableProperty] private GroupOutfit? _own;

    partial void OnSelectedChanged(NpcGroup? value) => Refresh();
    partial void OnSexChanged(int value) => Refresh();

    public async void Refresh()
    {
        if (main.Analysis is not { } analysis || Selected is not { } group) return;
        bool? female = Female;
        var keep = Outfit?.Outfit;
        var report = await Task.Run(() => GroupReport.For(analysis, group, female));
        if (!ReferenceEquals(analysis, main.Analysis) || group != Selected) return;
        Report = report;
        BarMaximum = report.Distributed.Count > 0 ? report.Distributed[0].Percent : 100;
        Summary = report.Npcs <= 0 ? "No NPC of this group exists at this player level."
            : $"{report.Npcs:N0} {(report.Placed ? "placed in the world" : "NPC records, none placed in the world: quests or scripts bring them")}. "
              + $"{report.DefaultPercent:0.#} % keep their own outfit, {100 - report.DefaultPercent:0.#} % get one of {report.Distributed.Count:N0} outfits.";
        Outfit = report.Distributed.FirstOrDefault(o => o.Outfit == keep);
    }

    partial void OnOutfitChanged(GroupOutfit? value)
    {
        Lines = value?.Lines?.Select(l => new LineShare(l.Line, l.Percent)).ToList() ?? [];
        Line = Lines.FirstOrDefault();
    }

    partial void OnLineChanged(LineShare? value)
    {
        if (value is not null) main.Show(value.Line, female: Female);
    }

    partial void OnOwnChanged(GroupOutfit? value)
    {
        if (value is not null) main.ShowOutfit(value.Outfit, female: Female);
    }

    private bool? Female => Sex switch { 1 => true, 2 => false, _ => null };

    /// <summary>A group for a faction, race, class, keyword or name typed by the user.</summary>
    [RelayCommand]
    private void AddGroup()
    {
        if (main.Analysis is not { } analysis || NpcGroup.FromText(NewGroup, analysis) is not { } group) return;
        var known = Groups.FirstOrDefault(g => g.Name.Equals(group.Name, StringComparison.OrdinalIgnoreCase));
        if (known is null) Groups.Insert(0, known = group);
        Selected = known;
        NewGroup = "";
    }

    [RelayCommand]
    private void AddOutfit()
    {
        if (Selected is { } group && main.Analysis is not null) main.AskForOutfit?.Invoke(Target.Of(group));
    }
}
