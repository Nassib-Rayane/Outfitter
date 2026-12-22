using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;
using Outfitter.Core.World;

namespace Outfitter.App.ViewModels;

public sealed record OutfitChoice(OutfitRecord Record, string Name, string? Mod);

/// <summary>Picks an outfit for a group or an NPC, and works out the chance to write for the share wanted.</summary>
public sealed partial class AddOutfitViewModel : ObservableObject
{
    private const int Shown = 400;

    private readonly MainViewModel _main;
    private readonly OutfitAnalysis _analysis;
    private readonly Target _target;
    private readonly IReadOnlyList<OutfitChoice> _all;
    private int _version;
    private string? _line;

    public string Title => $"Give an outfit to {_target.Label}";

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private IReadOnlyList<OutfitChoice> _outfits = [];
    [ObservableProperty] private string _count = "";
    [ObservableProperty] private OutfitChoice? _selected;
    [ObservableProperty] private OutfitViewModel? _outfit;
    [ObservableProperty] private int _sex;
    [ObservableProperty] private bool _unnamedOnly;
    [ObservableProperty] private bool _lastResort;
    [ObservableProperty] private string _share = "10";
    [ObservableProperty] private string _info = "Pick an outfit.";
    [ObservableProperty] private string _preview = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(AddCommand))] private bool _canAdd;

    public event Action? Done;

    public AddOutfitViewModel(MainViewModel main, Target target)
    {
        (_main, _analysis, _target) = (main, main.Analysis!, target);
        var setup = _analysis.Setup;
        _all = [.. setup.Layers.Outfits.Values.Select(o => new OutfitChoice(o, setup.World.Describe(o.Key), setup.World.ModOf(o.Key.ModKey.FileName))).OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase)];
        Filter();
    }

    partial void OnSearchChanged(string value) => Filter();

    private void Filter()
    {
        var words = Search.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var found = _all.Where(o => Array.TrueForAll(words, w => o.Name.Contains(w, StringComparison.OrdinalIgnoreCase) || o.Mod?.Contains(w, StringComparison.OrdinalIgnoreCase) == true)).ToList();
        Outfits = found.Count > Shown ? found[..Shown] : found;
        Count = found.Count > Shown ? $"First {Shown} of {found.Count:N0} outfits: type part of a name or of a mod" : $"{found.Count:N0} outfits";
    }

    partial void OnSelectedChanged(OutfitChoice? value)
    {
        Outfit = value is null ? null : new(_main, value.Record.Key, _target.Npc, Sex switch { 1 => true, 2 => false, _ => null });
        Compute();
    }

    partial void OnSexChanged(int value)
    {
        if (value > 0 && Outfit is { AnySex: true } outfit) outfit.Sex = value - 1;
        Compute();
    }

    partial void OnUnnamedOnlyChanged(bool value) => Compute();
    partial void OnLastResortChanged(bool value) => Compute();
    partial void OnShareChanged(string value) => Compute();

    private async void Compute()
    {
        int version = ++_version;
        CanAdd = false;
        if (Selected is not { } outfit) return;
        string typed = Share.Trim().TrimEnd('%').Trim();
        if (!(double.TryParse(typed, NumberStyles.Float, CultureInfo.CurrentCulture, out double share) || double.TryParse(typed, NumberStyles.Float, CultureInfo.InvariantCulture, out share)) || share is <= 0 or > 100)
        {
            (Info, Preview) = ("Give a share above 0 and up to 100.", "");
            return;
        }
        await Task.Delay(150);
        if (version != _version) return;
        bool? female = Sex switch { 1 => true, 2 => false, _ => null };
        bool unnamed = UnnamedOnly;
        var place = LastResort ? LinePlace.Last : LinePlace.First;
        var world = _analysis.Setup.World;
        string Write(double percent) => NewLine.Write(outfit.Record, world, _target, female, unnamed, percent);
        var (npcs, unreachable, placed, open) = await Task.Run(() => _analysis.Try(NewLine.Parse(Write(100)), place));
        if (version != _version) return;

        const string LeftAlone = "SkyPatcher or Dynamic NPCs changed their outfit, and SPID leaves those NPCs alone";
        if (npcs <= 0 && unreachable > 0)
        {
            (Info, Preview) = ($"This would have no effect: {LeftAlone}.", "");
            return;
        }
        if (npcs <= 0)
        {
            (Info, Preview) = ("None of these NPCs can wear it: SPID only replaces an existing outfit, and refuses armors with no model for the NPC's race.", "");
            return;
        }
        double chance = open > 0 ? share / open : double.PositiveInfinity;
        bool reachable = chance <= 100.0001;
        chance = Math.Min(chance, 100);
        string who = $"{npcs:N0} {(placed ? "NPCs in the world" : "NPC records, none placed in the world")} can get it.";
        if (unreachable > 0) who += $" {unreachable:N0} others cannot: {LeftAlone}.";
        Info = !reachable ? $"{who} Lines read before leave only {open * 100:0.#} % of them, so {open * 100:0.#} % is the most it can reach."
            : open < 0.9995 ? $"{who} Lines read before take {(1 - open) * 100:0.#} % of them, so a chance of {chance:0.##} % gives {share:0.##} %."
            : who;
        _line = Write(chance);
        Preview = _line;
        CanAdd = open > 0;
    }

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        if (_line is null) return;
        string sex = Sex switch { 1 => ", women only", 2 => ", men only", _ => "" };
        var added = new AddedLine(_line, LastResort ? LinePlace.Last : LinePlace.First, $"{Share.Trim().TrimEnd('%').Trim()} % of {_target.Label}{sex}{(UnnamedOnly ? ", unnamed only" : "")}");
        Done?.Invoke();
        _ = _main.ChangeAsync(_main.Changes.Add(added));
    }
}
