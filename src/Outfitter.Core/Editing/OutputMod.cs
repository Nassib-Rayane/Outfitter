using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Outfitter.Core.Spid;

namespace Outfitter.Core.Editing;

/// <summary>A file the changes come to.</summary>
/// <param name="CopiedFrom">The mod whose file it replaces, or null for the user's own lines.</param>
/// <param name="Changed">Changes to that mod's lines, by line number in this file.</param>
public sealed record OutputFile(string Name, byte[] Content, string? CopiedFrom, IReadOnlyDictionary<int, EditedLine> Changed)
{
    public string Text => SpidParser.ReadText(Content);
}

/// <summary>What applying would do to the output mod.</summary>
public sealed record OutputPlan(IReadOnlyList<OutputFile> Files, IReadOnlyList<EditedLine> Lost);

/// <summary>
/// The MO2 mod Outfitter writes to, and the only place it writes in MO2. It holds the user's
/// lines, copies of the files it changes lines in, and the list of changes itself.
/// </summary>
public sealed class OutputMod(string modsFolder, string historyFolder)
{
    public const string Name = "Outfitter Output";
    public const string FirstFile = "!Outfitter_DISTR.ini";
    public const string LastFile = "~Outfitter_DISTR.ini";
    private const string ManifestFile = "outfitter.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() },
    };

    /// <param name="Sources">Hash of each file a copy was made of, to notice when its mod updates it.</param>
    private sealed record Manifest(int Version, ChangeSet Changes, Dictionary<string, string> Sources, string[] Files);

    public string Folder { get; } = Path.Combine(modsFolder, Name);
    public bool Exists => File.Exists(ManifestPath);
    private string ManifestPath => Path.Combine(Folder, ManifestFile);

    public static bool IsOwn(string fileName) =>
        fileName.Equals(FirstFile, StringComparison.OrdinalIgnoreCase) || fileName.Equals(LastFile, StringComparison.OrdinalIgnoreCase);

    private Manifest? ReadManifest() => Exists ? JsonSerializer.Deserialize<Manifest>(File.ReadAllText(ManifestPath), Json) : null;

    /// <summary>The changes applied last.</summary>
    public ChangeSet Applied => ReadManifest()?.Changes ?? ChangeSet.Empty;

    /// <summary>Files whose mod changed them since Outfitter copied them: applying again takes the update in.</summary>
    public IReadOnlyList<string> Outdated(IEnumerable<SpidFile> files)
    {
        var sources = ReadManifest()?.Sources;
        if (sources is null) return [];
        return [.. files.Where(f => sources.TryGetValue(f.Name, out var hash) && hash != Hash(File.ReadAllBytes(f.FullPath))).Select(f => f.Name)];
    }

    /// <summary>The files a set of changes comes to. Nothing is written.</summary>
    public static OutputPlan Plan(ChangeSet changes, IReadOnlyList<SpidFile> files)
    {
        var result = new List<OutputFile>();
        var lost = new List<EditedLine>();
        foreach (var (place, name) in new[] { (LinePlace.First, FirstFile), (LinePlace.Last, LastFile) })
        {
            var lines = changes.Added.Where(a => a.Place == place).ToList();
            if (lines.Count == 0) continue;
            var text = new StringBuilder();
            text.Append("; Written by Outfitter. Change these lines there: this file is rebuilt each time.\r\n");
            text.Append(place == LinePlace.First ? "; Read before every other mod's file.\r\n" : "; Read after every other mod's file: for NPCs nothing else dressed.\r\n");
            foreach (var line in lines)
            {
                if (line.Note is { Length: > 0 }) text.Append("\r\n; ").Append(line.Note.ReplaceLineEndings(" ")).Append("\r\n");
                text.Append(line.Text).Append("\r\n");
            }
            result.Add(new(name, new UTF8Encoding(false).GetBytes(text.ToString()), null, new Dictionary<int, EditedLine>()));
        }
        foreach (var group in changes.Edited.GroupBy(e => e.File, StringComparer.OrdinalIgnoreCase))
        {
            var file = files.FirstOrDefault(f => f.Name.Equals(group.Key, StringComparison.OrdinalIgnoreCase));
            if (file is null)
            {
                lost.AddRange(group);
                continue;
            }
            var rewritten = SpidText.Rewrite(File.ReadAllBytes(file.FullPath), group);
            lost.AddRange(rewritten.Lost);
            if (rewritten.Changed.Count > 0) result.Add(new(file.Name, rewritten.Content, file.Mod, rewritten.Changed));
        }
        return new(result, lost);
    }

    /// <summary>The files SPID would read with the changes made, in its order, without writing anything.</summary>
    public static IReadOnlyList<SpidFile> Preview(OutputPlan plan, IReadOnlyList<SpidFile> files)
    {
        var written = plan.Files.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        var result = files.Select(f => written.Remove(f.Name, out var copy) ? SpidParser.Parse(f.Name, f.Mod, f.FullPath, copy.Text, f.HiddenCopies) : f).ToList();
        result.AddRange(written.Values.Select(w => SpidParser.Parse(w.Name, Name, "", w.Text)));
        return [.. result.OrderBy(f => f.Name, StringComparer.Ordinal)];
    }

    /// <summary>Writes the changes to the mod, keeping its previous state for <see cref="Undo"/>.</summary>
    public OutputPlan Apply(ChangeSet changes, IReadOnlyList<SpidFile> files)
    {
        var plan = Plan(changes, files);
        var before = ReadManifest();
        KeepState();

        Directory.CreateDirectory(Folder);
        var names = plan.Files.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var old in before?.Files ?? [])
            if (!names.Contains(old)) File.Delete(Path.Combine(Folder, old));
        foreach (var file in plan.Files) Write(Path.Combine(Folder, file.Name), file.Content);

        var sources = plan.Files.Where(f => f.CopiedFrom is not null)
            .ToDictionary(f => f.Name, f => Hash(File.ReadAllBytes(files.First(s => s.Name == f.Name).FullPath)), StringComparer.OrdinalIgnoreCase);
        Write(ManifestPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Manifest(1, changes, sources, [.. names]), Json)));
        return plan;
    }

    public bool CanUndo => History().Any();

    /// <summary>Puts the mod back exactly as it was before the last change.</summary>
    public bool Undo()
    {
        if (History().LastOrDefault() is not { } last) return false;
        foreach (var name in (ReadManifest()?.Files ?? []).Append(ManifestFile)) File.Delete(Path.Combine(Folder, name));
        foreach (var kept in Directory.EnumerateFiles(last)) Write(Path.Combine(Folder, Path.GetFileName(kept)), File.ReadAllBytes(kept));
        Directory.Delete(last, recursive: true);
        return true;
    }

    private IEnumerable<string> History() => Directory.Exists(historyFolder) ? Directory.EnumerateDirectories(historyFolder).Order(StringComparer.Ordinal) : [];

    private void KeepState()
    {
        string folder = Path.Combine(historyFolder, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(folder);
        foreach (var name in (ReadManifest()?.Files ?? []).Append(ManifestFile))
        {
            string path = Path.Combine(Folder, name);
            if (File.Exists(path)) File.Copy(path, Path.Combine(folder, name));
        }
    }

    /// <summary>Never leaves half a file behind.</summary>
    private static void Write(string path, byte[] content)
    {
        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    private static string Hash(byte[] content) => Convert.ToHexString(SHA256.HashData(content));
}
