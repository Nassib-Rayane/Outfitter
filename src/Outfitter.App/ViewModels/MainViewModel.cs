using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Outfitter.Core;
using Outfitter.Core.Analysis;
using Outfitter.Core.Editing;
using Outfitter.Core.World;
using Outfitter.View3D;
using Mutagen.Bethesda.Plugins;

namespace Outfitter.App.ViewModels;

/// <summary>The setup, the changes in progress, and the analysis every tab shows.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private Settings _settings = Settings.Load();
    private Populations? _populations;
    private int _version;
    private bool _computing;

    [ObservableProperty] private string _status = "Starting...";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Ready), nameof(Idle))] private bool _busy = true;
    [ObservableProperty] private int _level = 30;
    [ObservableProperty] private string _profile = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Ready))] private OutfitAnalysis? _analysis;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPanel))] private LineDetailViewModel? _detail;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasPanel))] private OutfitViewModel? _outfit;
    [ObservableProperty] private int _tab;

    public Setup? Setup { get; private set; }

    /// <summary>Dresses NPCs for the 3D views.</summary>
    public Dresser Dresser => _dresser?.Setup == Setup ? _dresser!.Value.Dresser : (_dresser = (Setup!, new(Setup!))).Value.Dresser;
    private (Setup Setup, Dresser Dresser)? _dresser;

    /// <summary>Whom outfits were last looked at on.</summary>
    public bool PreviewOnWomen { get; set; } = true;
    public bool HasPanel => Detail is not null || Outfit is not null;
    public ChangeSet Changes { get; private set; } = ChangeSet.Empty;
    public OutputPlan? Plan { get; private set; }

    /// <summary>The analysis with the changes already applied, to compare the pending ones with.</summary>
    public OutfitAnalysis? AppliedAnalysis { get; private set; }

    public bool Ready => !Busy && Analysis is not null;
    public bool Idle => !Busy;

    public GroupsViewModel Groups { get; }
    public NpcsViewModel Npcs { get; }
    public LinesViewModel Lines { get; }
    public LinesViewModel Problems { get; }
    public ChangesViewModel Pending { get; }
    public InGameViewModel InGame { get; }

    public MainViewModel()
    {
        Groups = new(this);
        Npcs = new(this);
        Lines = new(this, problems: false);
        Problems = new(this, problems: true);
        Pending = new(this);
        InGame = new(this);
    }

    /// <summary>Opens another window than the main one; set by the main window.</summary>
    public Action<Target>? AskForOutfit { get; set; }
    public Action<OutfitViewModel>? Enlarge { get; set; }

    /// <summary>Asks for the MO2 folder; null when the user gives up. Set by the main window.</summary>
    public Func<string?, string?>? AskForMo2 { get; set; }

    /// <summary>Works on another MO2 folder.</summary>
    [RelayCommand]
    private async Task ChooseMo2Async()
    {
        if (AskForMo2?.Invoke(_settings.Mo2Folder) is not { } folder) return;
        if (!Settings.IsSkyrim(folder))
        {
            Status = $"{folder} is not the folder of an MO2 instance for Skyrim Special Edition: it is the one with ModOrganizer.ini in it.";
            return;
        }
        _settings = new(folder);
        _settings.Save();
        await LoadAsync();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (_settings.FindMo2() is not { } mo2)
        {
            Busy = false;
            Status = "Choose your MO2 folder to start: the one with ModOrganizer.ini in it.";
            await ChooseMo2Async();
            return;
        }
        Busy = true;
        var log = new Progress<string>(text => Status = text);
        try
        {
            var setup = await Task.Run(() => Setup.Load(mo2, _settings.Profile, log));
            Setup = setup;
            Profile = setup.Profile.Name;
            Level = _settings.PlayerLevel ?? await Task.Run(() => SaveGames.LatestPlayerLevel(setup.Profile)) ?? 30;
            _populations = null;
            Changes = setup.Output.Applied;
            AppliedAnalysis = null;
            await RecomputeAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status = $"Could not read the setup in {mo2}: {ex.Message}";
            Busy = false;
        }
    }

    /// <summary>Another player level, kept for the next time.</summary>
    [RelayCommand]
    private async Task SetLevelAsync()
    {
        Level = Math.Clamp(Level, 1, 300);
        if (_populations?.AtLevel.PlayerLevel == Level) return;
        _settings = _settings with { PlayerLevel = Level };
        _settings.Save();
        AppliedAnalysis = null;
        await RecomputeAsync();
    }

    public Task ChangeAsync(ChangeSet changes)
    {
        Changes = changes;
        return RecomputeAsync();
    }

    /// <summary>Computes everything again; when asked again meanwhile, only the last state counts.</summary>
    public async Task RecomputeAsync()
    {
        _version++;
        if (_computing || Setup is not { } setup) return;
        _computing = Busy = true;
        var log = new Progress<string>(text => Status = text);
        try
        {
            while (true)
            {
                int version = _version, level = Level;
                var changes = Changes;
                var (populations, plan, analysis, applied) = await Task.Run(() =>
                {
                    var people = _populations?.AtLevel.PlayerLevel == level ? _populations : new Populations(setup, level);
                    var output = OutputMod.Plan(changes, setup.SpidFiles);
                    var result = new OutfitAnalysis(people, output, log);
                    var before = setup.Output.Applied;
                    var baseline = changes.SameAs(before) ? result
                        : AppliedAnalysis is { } known && ReferenceEquals(known.Population, people.AtLevel) ? known
                        : new OutfitAnalysis(people, OutputMod.Plan(before, setup.SpidFiles), log);
                    return (people, output, result, baseline);
                });
                if (version != _version) continue;
                _populations = populations;
                Plan = plan;
                AppliedAnalysis = applied;
                Analysis = analysis;
                break;
            }
            var spid = Analysis!.Distributions.Count(d => d.State is DistributionState.Works or DistributionState.Weakened);
            Status = $"{Setup.World.Npcs.Count:N0} NPC records, {Analysis.Distributions.Count:N0} lines handing out outfits, {spid:N0} of them reach someone.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Status = $"The computation failed: {ex.Message}";
        }
        finally
        {
            _computing = Busy = false;
        }
    }

    partial void OnAnalysisChanged(OutfitAnalysis? value)
    {
        if (value is null) return;
        Groups.Refresh();
        Npcs.Refresh();
        Lines.Refresh();
        Problems.Refresh();
        Pending.Refresh();
        InGame.Refresh();
        // The line on show, as it is now.
        if (Detail is { } detail) Show(value.Distributions.FirstOrDefault(d => d.IsSameLine(detail.Line)), Outfit?.On, Outfit?.Sex == 0);
        else if (Outfit is { } outfit) ShowOutfit(outfit.Outfit, outfit.On, outfit.Sex == 0);
    }

    /// <summary>Puts a line and its outfit in the panel on the right.</summary>
    /// <param name="on">The NPC to show the outfit on.</param>
    /// <param name="female">Otherwise, on a woman or a man; null for the one looked at last.</param>
    public void Show(Distribution? line, NpcRecord? on = null, bool? female = null)
    {
        if (line is null)
        {
            (Detail, Outfit) = (null, null);
            return;
        }
        PutOutfit(line.Outfit, on, Analysis?.SexOf(line) ?? female, line);
        if (Detail is null || !ReferenceEquals(Detail.Line, line)) Detail = new(this, line);
    }

    /// <summary>Puts an outfit no line hands out in the panel on the right.</summary>
    public void ShowOutfit(FormKey outfit, NpcRecord? on = null, bool? female = null)
    {
        PutOutfit(outfit, on, female, null);
        Detail = null;
    }

    private void PutOutfit(FormKey outfit, NpcRecord? on, bool? female, Distribution? line)
    {
        if (Setup is not { } setup || !setup.Layers.Outfits.ContainsKey(outfit)) Outfit = null;
        else if (Outfit is not { } now || now.Setup != setup || now.Outfit != outfit || now.On?.Key != on?.Key || (on is null && female is { } sex && now.Sex == 0 != sex)
                 || (on is not null && (now.Line is null != line is null || (line is not null && !line.IsSameLine(now.Line!))))) Outfit = new(this, outfit, on, female, line);
    }
}
