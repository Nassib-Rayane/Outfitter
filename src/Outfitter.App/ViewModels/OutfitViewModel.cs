using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core;
using Outfitter.Core.Analysis;
using Outfitter.Core.World;
using Outfitter.View3D;
using Outfitter.View3D.Drawing;

namespace Outfitter.App.ViewModels;

public sealed record PieceRow(string Name, string? Tip, string? Problem);

/// <param name="Mod">The mod these pieces come from, or null when it is the outfit's own.</param>
public sealed record PieceGroup(ModSource? Mod, IReadOnlyList<PieceRow> Rows);

/// <summary>An outfit: its mod, its pieces, and how it looks on someone.</summary>
public sealed partial class OutfitViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly int _largest;
    private CancellationTokenSource? _running;
    private int _draw, _look;
    private IReadOnlyList<Wearer>? _looks;

    public Setup Setup { get; }
    public FormKey Outfit { get; }

    /// <summary>The NPC it is shown on, or null for anyone.</summary>
    public NpcRecord? On { get; }

    /// <summary>The line that hands it out, when one was picked.</summary>
    public Distribution? Line { get; }
    public string Name { get; }
    public ModSource? Mod { get; }

    /// <summary>All it can hold, leveled lists included.</summary>
    public IReadOnlyList<string> Contents { get; }
    public bool AnySex => On is null;

    [ObservableProperty] private Scene? _scene;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowContents))] private IReadOnlyList<PieceGroup> _pieces = [];
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ShowContents))] private bool _varies;
    [ObservableProperty] private string? _note;

    /// <summary>Whether the NPC can have several bodies.</summary>
    [ObservableProperty] private bool _several;

    /// <summary>Which of them is shown.</summary>
    [ObservableProperty] private string? _shown;
    [ObservableProperty] private string? _caption;
    [ObservableProperty] private string? _problems;
    [ObservableProperty] private bool _working = true;

    /// <summary>0 for a woman, 1 for a man.</summary>
    [ObservableProperty] private int _sex;

    public bool ShowContents => !Working && (Varies || Pieces.Count == 0) && Contents.Count > 0;

    public OutfitViewModel(MainViewModel main, FormKey outfit, NpcRecord? on = null, bool? female = null, Distribution? line = null, int largest = 1024, int draw = 0, int look = 0)
    {
        (_main, Setup, Outfit, On, Line, _largest, _draw, _look) = (main, main.Setup!, outfit, on, line, largest, draw, look);
        Name = Setup.World.Describe(outfit);
        Mod = Setup.SourceOf(outfit);
        Contents = OutfitPieces.Of(Setup.Layers, outfit);
        _sex = (on?.Female ?? female ?? main.PreviewOnWomen) ? 0 : 1;
        _ = DressAsync();
    }

    partial void OnSexChanged(int value)
    {
        _main.PreviewOnWomen = value == 0;
        _ = DressAsync();
    }

    partial void OnWorkingChanged(bool value) => OnPropertyChanged(nameof(ShowContents));

    [RelayCommand]
    private Task DrawAgainAsync()
    {
        _draw++;
        return DressAsync();
    }

    [RelayCommand]
    private Task AnotherNpcAsync()
    {
        _look++;
        return DressAsync();
    }

    [RelayCommand]
    private void Enlarge() => _main.Enlarge?.Invoke(new(_main, Outfit, On, Sex == 0, Line, 2048, _draw, _look));

    private async Task DressAsync()
    {
        _running?.Cancel();
        var stop = _running = new CancellationTokenSource();
        Working = true;
        try
        {
            var dresser = _main.Dresser;
            int level = _main.Level, draw = _draw, look = _look;
            bool female = Sex == 0;
            var (known, analysis) = (_looks, _main.Analysis);
            var (looks, dressed) = await Task.Run(() =>
            {
                var who = On is not { } npc ? Wearers.Default(Setup, female) is { } someone ? [new(someone, someone.Name ?? "")] : []
                    : known ?? Wearers.Of(Setup.Layers, npc, Outfit, level, analysis?.VariantsOf(npc.Key, Line));
                return (who, who.Count == 0 ? null : dresser.Dress(Outfit, who[look % who.Count].Body, level, draw, _largest, stop.Token));
            }, stop.Token);
            if (stop.IsCancellationRequested) return;
            if (On is not null) _looks = looks;
            Several = looks.Count > 1;
            Pieces = dressed is null ? [] : [.. dressed.Pieces.GroupBy(p => p.Mod == Mod ? null : p.Mod).OrderBy(g => g.Key is not null).Select(g => new PieceGroup(g.Key, [.. g.Select(p => new PieceRow(p.Name, p.MeshMod is { } mesh ? $"Its mesh is the one of {mesh}" : null, p.Problem))]))];
            Varies = dressed?.Random == true;
            Note = dressed is null ? "Nothing tells who this NPC is in game: the list it is built on is empty." : dressed.Note;
            Problems = dressed is { Problems.Count: > 0 } ? string.Join("\n", dressed.Problems) : null;
            Caption = dressed is { Scene.Parts.Count: > 0 } ? $"On {looks[look % looks.Count].Name}{(Several ? $"\n{look % looks.Count + 1} of {looks.Count}" : "")}" : null;
            Shown = Several ? $"The game picks one of several NPCs for it. This one is {looks[look % looks.Count]}." : null;
            Scene = dressed?.Scene;
            Working = false;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (stop.IsCancellationRequested) return;
            (Scene, Note, Working) = (null, $"It could not be drawn: {ex.Message}", false);
        }
    }
}
