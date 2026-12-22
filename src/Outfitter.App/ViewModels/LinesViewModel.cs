using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using Outfitter.Core.Analysis;

namespace Outfitter.App.ViewModels;

/// <summary>A choice of the state filter; no states means all of them.</summary>
public sealed record StateFilter(string Name, params DistributionState[] States);

/// <summary>Every line that hands out an outfit, or only the ones with a problem.</summary>
public sealed partial class LinesViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly DistributionState[] _scope;

    public IReadOnlyList<StateFilter> States { get; }

    [ObservableProperty] private ICollectionView? _view;
    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private StateFilter _state;
    [ObservableProperty] private string _count = "";
    [ObservableProperty] private Distribution? _selected;

    public bool IsProblems { get; }

    /// <summary>Problems that are about files and not lines.</summary>
    [ObservableProperty] private string? _notes;

    public LinesViewModel(MainViewModel main, bool problems)
    {
        _main = main;
        IsProblems = problems;
        _scope = problems ? [DistributionState.Broken, DistributionState.NoEffect, DistributionState.Weakened, DistributionState.OtherLevel] : [];
        States =
        [
            problems ? new("All problems", _scope) : new("All states"),
            .. problems ? Array.Empty<StateFilter>() : [new("Works", DistributionState.Works)],
            new("Broken", DistributionState.Broken), new("No effect", DistributionState.NoEffect), new("Weakened", DistributionState.Weakened),
            new("At another level", DistributionState.OtherLevel),
            .. problems ? Array.Empty<StateFilter>() : [new("Mod not installed", DistributionState.Optional), new("Switched off", DistributionState.Off)],
        ];
        _state = States[0];
    }

    partial void OnFilterChanged(string value) => Apply();
    partial void OnStateChanged(StateFilter value) => Apply();

    partial void OnSelectedChanged(Distribution? value)
    {
        if (value is not null) _main.Show(value);
    }

    public void Refresh()
    {
        if (_main.Analysis is not { } analysis || _main.Setup is not { } setup) return;
        var keep = Selected;
        IEnumerable<Distribution> lines = analysis.Distributions;
        if (IsProblems) lines = lines.Where(d => _scope.Contains(d.State)).OrderBy(d => Array.IndexOf(_scope, d.State));
        View = new ListCollectionView(lines.ToList());
        Apply();
        Selected = keep is null ? null : analysis.Distributions.FirstOrDefault(d => d.IsSameLine(keep));
        if (!IsProblems) return;

        var notes = setup.SpidFiles.Where(f => f.HiddenCopies.Count > 0).Select(f => $"{f.Name}: the one of {f.Mod} hides the one of {string.Join(", ", f.HiddenCopies)}.").ToList();
        Notes = notes.Count == 0 ? null : $"{notes.Count} SPID files hide another mod's file of the same name, whose lines do nothing:\n" + string.Join("\n", notes);
    }

    private void Apply()
    {
        if (View is not { } view) return;
        var words = Filter.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var states = State.States;
        view.Filter = o => o is Distribution d && (states.Length == 0 || states.Contains(d.State))
            && Array.TrueForAll(words, w => Has(d.OutfitName, w) || Has(d.Mod, w) || Has(d.OutfitMod, w) || Has(d.Text, w) || Has(d.File, w) || Has(d.Reason, w));
        int count = view.Cast<object>().Count();
        Count = $"{count:N0} line{(count == 1 ? "" : "s")}";

        static bool Has(string? text, string word) => text?.Contains(word, StringComparison.OrdinalIgnoreCase) == true;
    }
}
