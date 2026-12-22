using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;

namespace Outfitter.App.ViewModels;

/// <summary>One change in the list, and how to take it back.</summary>
public sealed record ChangeRow(string What, string Line, string File, bool IsApplied, Func<ChangeSet, ChangeSet> TakeBack);

/// <summary>What the user changed, what it does to NPCs, and the files it comes to.</summary>
public sealed partial class ChangesViewModel(MainViewModel main) : ObservableObject
{
    private OutfitAnalysis? _reported;
    private IReadOnlyList<GroupReport> _before = [];

    [ObservableProperty] private IReadOnlyList<ChangeRow> _rows = [];
    [ObservableProperty] private IReadOnlyList<GroupEffect> _effects = [];
    [ObservableProperty] private string _effectsNote = "";
    [ObservableProperty] private string _files = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string? _note;
    [ObservableProperty] private string _header = "Changes";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(ApplyCommand), nameof(DiscardCommand))] private bool _isPending;
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(UndoCommand))] private bool _canUndo;

    public async void Refresh()
    {
        if (main.Analysis is not { } analysis || main.Setup is not { } setup || main.Plan is not { } plan) return;
        var (changes, applied) = (main.Changes, setup.Output.Applied);
        Rows =
        [
            .. changes.Added.Select(a => new ChangeRow(a.Place == LinePlace.First ? "Added" : "Added as last resort", a.Text, a.Note ?? "", applied.Added.Contains(a), c => c.Remove(a))),
            .. changes.Edited.Select(e => new ChangeRow(e.Percent is { } p ? $"Chance set to {p:0.##} %" : "Switched off", e.Text, e.File, applied.Edited.Contains(e), c => c.Revert(e))),
        ];
        IsPending = !changes.SameAs(applied);
        CanUndo = setup.Output.CanUndo;
        int waiting = Rows.Count(r => !r.IsApplied);
        Header = IsPending ? $"Changes ({Math.Max(waiting, 1)} to apply)" : "Changes";
        Files = plan.Files.Count == 0 ? "" : string.Join("\n\n", plan.Files.Select(Show));

        var outdated = setup.Output.Outdated(setup.SpidFiles);
        Note = string.Join("\n", new[]
        {
            plan.Lost.Count > 0 ? $"{plan.Lost.Count} changed lines are no longer in their mod's file, so the change does nothing: {string.Join("; ", plan.Lost.Select(l => $"{l.File}: {l.Text}"))}" : null,
            outdated.Count > 0 ? $"Their mods updated these files since: {string.Join(", ", outdated)}. Apply again to take the update in." : null,
            !changes.IsEmpty || setup.Output.Exists ? setup.OutputProblem() is { } problem ? problem + "." : null : null,
        }.Where(n => n is not null));
        if (Note.Length == 0) Note = null;

        Summary = changes.IsEmpty && !IsPending ? "Nothing is changed. Add an outfit from Groups or NPCs, or pick a line to change its chance."
            : IsPending ? $"Not written yet. Apply writes them to the MO2 mod '{OutputMod.Name}'; no other mod is touched."
            : $"All of it is in the MO2 mod '{OutputMod.Name}'.";
        if (!IsPending || main.AppliedAnalysis is not { } baseline)
        {
            (Effects, EffectsNote) = ([], "");
            return;
        }
        (Effects, EffectsNote) = ([], "Working it out...");
        var effects = await Task.Run(() =>
        {
            if (!ReferenceEquals(_reported, baseline)) (_before, _reported) = (GroupEffect.Reports(baseline), baseline);
            return GroupEffect.Between(_before, GroupEffect.Reports(analysis));
        });
        if (ReferenceEquals(analysis, main.Analysis)) (Effects, EffectsNote) = (effects, effects.Count == 0 ? "No known group sees a difference." : "");
    }

    /// <summary>The user's own lines whole; of a copied file only what changes.</summary>
    private static string Show(OutputFile file)
    {
        if (file.CopiedFrom is null) return $"{file.Name}\n{file.Text.ReplaceLineEndings("\n").TrimEnd()}";
        var lines = file.Text.ReplaceLineEndings("\n").Split('\n');
        return $"{file.Name}  (copy of the one in {file.CopiedFrom})\n" + string.Join("\n", file.Changed.OrderBy(c => c.Key).Select(c =>
            c.Value.Off ? $"{c.Key,5}: {lines[c.Key - 1]}" : $"{c.Key - 1,5}: {lines[c.Key - 2]}\n{c.Key,5}: {lines[c.Key - 1]}"));
    }

    [RelayCommand]
    private Task TakeBackAsync(ChangeRow row) => main.ChangeAsync(row.TakeBack(main.Changes));

    [RelayCommand(CanExecute = nameof(IsPending))]
    private async Task ApplyAsync()
    {
        var setup = main.Setup!;
        try
        {
            await Task.Run(() => setup.Output.Apply(main.Changes, setup.SpidFiles));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            Note = $"Could not write to '{OutputMod.Name}': {ex.Message}";
            return;
        }
        await main.RecomputeAsync();
    }

    [RelayCommand(CanExecute = nameof(IsPending))]
    private Task DiscardAsync() => main.ChangeAsync(main.Setup!.Output.Applied);

    /// <summary>Puts the mod back as it was before the last Apply.</summary>
    [RelayCommand(CanExecute = nameof(CanUndo))]
    private async Task UndoAsync()
    {
        var setup = main.Setup!;
        await Task.Run(setup.Output.Undo);
        await main.ChangeAsync(setup.Output.Applied);
    }
}
