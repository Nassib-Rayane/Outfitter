using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;
using Outfitter.Core.World;

namespace Outfitter.App.ViewModels;

/// <summary>One line in full: what it does, what is in its way, and what the user can change about it.</summary>
public sealed partial class LineDetailViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public Distribution Line { get; }

    /// <summary>The mod that hands the outfit out.</summary>
    public ModSource? Mod { get; }

    [ObservableProperty] private IReadOnlyList<Blocker>? _blockers;
    [ObservableProperty] private string _chance;
    [ObservableProperty] private string _share;
    [ObservableProperty] private string? _message;

    public LineDetailViewModel(MainViewModel main, Distribution line)
    {
        _main = main;
        Line = line;
        Mod = main.Setup!.SourceOf(line.Mod, line.File);
        _chance = Format(line.Declared);
        _share = Format(line.Real);
        if (line.Rule >= 0) _ = FindBlockersAsync(main.Analysis!);
    }

    public string Where => $"{Line.File}, line {Line.SourceNumber}";
    public string Reach => Line.State is DistributionState.Broken or DistributionState.Optional or DistributionState.Off ? "" : Line.Placed > 0 ? $"{Line.Placed:N0} NPCs in the world" : $"{Line.Records:N0} NPC records, none placed in the world";
    public bool HasNumbers => Line.State is DistributionState.Works or DistributionState.Weakened or DistributionState.NoEffect && Line.Records > 0;
    public string? Remarks => Line.Remarks.Count == 0 ? null : string.Join("\n", Line.Remarks);

    public bool IsAdded => Line.Added;
    public bool IsOff => Line.State == DistributionState.Off;
    public bool IsChanged => Line.Change is not null;

    /// <summary>Lines SPID can read, whose chance means something.</summary>
    public bool CanEdit => Line.SpidLine is not null && Line.OutfitName.Length > 0 && Line.State is not (DistributionState.Broken or DistributionState.Optional) || IsChanged;
    public bool CanSwitchOff => CanEdit && !IsOff && !IsAdded;
    public bool CanMoveFirst => CanEdit && !IsOff && !IsAdded;
    public bool CanSetShare => CanEdit && !IsOff && Line.Real > 0;

    private async Task FindBlockersAsync(OutfitAnalysis analysis)
    {
        var all = await Task.Run(() => analysis.BlockersOf(Line.Rule));
        Blockers = [.. all.Where(b => b.Percent >= 0.05).Take(12)];
    }

    private static string Format(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);

    private double? Read(string text)
    {
        text = text.Trim().TrimEnd('%').Trim();
        if ((double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) && value is >= 0 and <= 100) return value;
        Message = "Give a number from 0 to 100.";
        return null;
    }

    [RelayCommand]
    private async Task SetChanceAsync()
    {
        if (Read(Chance) is { } percent) await ApplyAsync(percent);
    }

    /// <summary>The chance that makes the line's real share the one wanted, all other lines staying as they are.</summary>
    [RelayCommand]
    private async Task SetShareAsync()
    {
        if (Read(Share) is not { } wanted) return;
        double open = Line.Real / Line.Declared;  // share of its NPCs still free when SPID gets to it
        double chance = wanted / open;
        if (chance > 100)
        {
            Message = $"Lines before it leave it {open * 100:0.#} % of its NPCs at most. Move it first to go beyond.";
            return;
        }
        await ApplyAsync(chance);
    }

    private Task ApplyAsync(double percent)
    {
        if (!IsAdded) return _main.ChangeAsync(_main.Changes.Edit(_main.Analysis!.Edit(Line, percent)));
        return Own is { } own ? _main.ChangeAsync(_main.Changes.Replace(own, own with { Text = SpidText.WithChance(own.Text, percent) })) : Task.CompletedTask;
    }

    [RelayCommand]
    private Task SwitchOffAsync() => _main.ChangeAsync(_main.Changes.Edit(_main.Analysis!.Edit(Line, null)));

    /// <summary>Back to what its mod wrote.</summary>
    [RelayCommand]
    private Task RevertAsync() => _main.ChangeAsync(_main.Changes.Revert(Line.Change!));

    /// <summary>The same line, read before every other mod's: its own copy is switched off.</summary>
    [RelayCommand]
    private Task MoveFirstAsync()
    {
        var added = new AddedLine(SpidText.WithChance(Line.Text, Line.Declared), LinePlace.First, $"Moved here from {Line.File} ({Line.Mod})");
        return _main.ChangeAsync(_main.Changes.Edit(_main.Analysis!.Edit(Line, null)).Add(added));
    }

    [RelayCommand]
    private Task RemoveAsync() => Own is { } own ? _main.ChangeAsync(_main.Changes.Remove(own)) : Task.CompletedTask;

    /// <summary>The user's own line this one was read from.</summary>
    private AddedLine? Own => _main.Changes.Added.FirstOrDefault(a => a.Text == Line.Text && (Line.File == OutputMod.FirstFile) == (a.Place == LinePlace.First));
}
