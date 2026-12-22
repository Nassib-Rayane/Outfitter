using System.Text.Json.Serialization;
using Outfitter.Core.Spid;

namespace Outfitter.Core.Editing;

public enum LinePlace
{
    /// <summary>Before every other mod's lines: the chance written is the real one.</summary>
    First,

    /// <summary>After every other line: only NPCs nothing else dressed.</summary>
    Last,
}

/// <summary>A line the user added, as SPID reads it.</summary>
public sealed record AddedLine(string Text, LinePlace Place, string? Note = null);

/// <summary>A change to a line of another mod's file.</summary>
/// <param name="Text">The original line, which finds it again when the mod updates its file.</param>
/// <param name="Occurrence">Which one, when the file repeats the same line (from 0).</param>
/// <param name="Percent">The new chance, or null to switch the line off.</param>
public sealed record EditedLine(string File, string Text, int Occurrence, double? Percent)
{
    [JsonIgnore] public bool Off => Percent is null;

    public bool IsAbout(EditedLine other) => File.Equals(other.File, StringComparison.OrdinalIgnoreCase) && Text == other.Text && Occurrence == other.Occurrence;
}

/// <summary>Everything the user changed. The files written are always rebuilt from it, so nothing piles up.</summary>
public sealed record ChangeSet
{
    public static readonly ChangeSet Empty = new();

    public IReadOnlyList<AddedLine> Added { get; init; } = [];
    public IReadOnlyList<EditedLine> Edited { get; init; } = [];

    [JsonIgnore] public bool IsEmpty => Added.Count + Edited.Count == 0;

    public ChangeSet Add(AddedLine line) => this with { Added = [.. Added, line] };

    public ChangeSet Remove(AddedLine line) => this with { Added = [.. Added.Where(a => !ReferenceEquals(a, line))] };

    public ChangeSet Replace(AddedLine line, AddedLine by) => this with { Added = [.. Added.Select(a => ReferenceEquals(a, line) ? by : a)] };

    /// <summary>Replaces any earlier change to the same line.</summary>
    public ChangeSet Edit(EditedLine line) => this with { Edited = [.. Edited.Where(e => !e.IsAbout(line)), line] };

    public ChangeSet Revert(EditedLine line) => this with { Edited = [.. Edited.Where(e => !e.IsAbout(line))] };

    public bool SameAs(ChangeSet other) => Added.SequenceEqual(other.Added) && Edited.Count == other.Edited.Count && Edited.All(other.Edited.Contains);

    /// <summary>The change that points at a line of a file as it stands on disk.</summary>
    public static EditedLine For(SpidFile file, SpidLine line, double? percent)
    {
        var same = SpidText.Lines(file.FullPath).Where(l => SpidText.Same(l.Text, line.Text)).Select(l => l.Number).ToList();
        return new(file.Name, line.Text, Math.Max(0, same.IndexOf(line.Number)), percent);
    }
}
