using System.Text;
using Outfitter.Core;
using Outfitter.Core.Editing;
using Outfitter.Core.Spid;

namespace Outfitter.Tests;

public sealed class EditingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("outfitter-tests").FullName;
    private string Mods => Path.Combine(_folder, "mods");
    private OutputMod Output => new(Mods, Path.Combine(_folder, "history"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private SpidFile Source(string name, string text)
    {
        string path = Path.Combine(_folder, "source", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return SpidParser.ParseFile(name, "Some Mod", path);
    }

    [Theory]
    [InlineData("Outfit = A", "Outfit = A|NONE|NONE|NONE|NONE|NONE|7.5")]
    [InlineData("Outfit = A|X||5/10|F", "Outfit = A|X|NONE|5/10|F|NONE|7.5")]
    [InlineData("Outfit=0x800 - Mod.esp | X | NONE | NONE | NONE | NONE | 20!", "Outfit = 0x800~Mod.esp|X|NONE|NONE|NONE|NONE|7.5!")]
    public void Changes_only_the_chance(string line, string expected)
    {
        Assert.Equal(expected, SpidText.WithChance(line, 7.5));
        Assert.Equal(7.5, Assert.Single(SpidParser.Parse("T_DISTR.ini", "T", "", expected).Entries).Percent, 6);
    }

    [Fact]
    public void Rewrites_a_file_and_leaves_the_rest_alone()
    {
        const string text = "; header\r\nOutfit = A|X\r\nOutfit = B|X\r\n\r\nOutfit = A|X\r\n; end";
        var edited = SpidText.Rewrite(Encoding.UTF8.GetBytes(text), [new("T_DISTR.ini", "Outfit = A|X", 1, 5), new("T_DISTR.ini", "Outfit = B|X", 0, null), new("T_DISTR.ini", "Outfit = Gone", 0, 5)]);
        Assert.Equal("; header\r\nOutfit = A|X\r\n; [Outfitter] off: Outfit = B|X\r\n\r\n; [Outfitter] was: Outfit = A|X\r\nOutfit = A|X|NONE|NONE|NONE|NONE|5\r\n; end", Encoding.UTF8.GetString(edited.Content));
        Assert.Equal("Outfit = Gone", Assert.Single(edited.Lost).Text);
        Assert.Equal([3, 6], edited.Changed.Keys.Order());
    }

    [Theory]
    [InlineData(new byte[] { 0xEF, 0xBB, 0xBF })]
    [InlineData(new byte[0])]
    public void Keeps_the_byte_order_mark(byte[] mark)
    {
        byte[] original = [.. mark, .. "Outfit = Été|X\r\n"u8];
        var content = SpidText.Rewrite(original, [new("T", "Outfit = Été|X", 0, null)]).Content;
        Assert.Equal([.. mark, .. "; [Outfitter] off: Outfit = Été|X\r\n"u8], content);
    }

    [Fact]
    public void Finds_a_line_SPID_has_tidied_since()
    {
        var edited = SpidText.Rewrite("Outfit = 0x12~A.esp|X,Y\n"u8.ToArray(), [new("T", "Outfit = 0x00000012 - A.esp | X , Y", 0, null)]);
        Assert.Empty(edited.Lost);
    }

    [Fact]
    public void Apply_then_undo_gives_back_the_same_bytes()
    {
        var file = Source("Bandits_DISTR.ini", "Outfit = A|NONE|BanditFaction|NONE|NONE|NONE|20\r\nOutfit = B|NONE|BanditFaction\r\n");
        var original = File.ReadAllBytes(file.FullPath);
        var first = ChangeSet.Empty.Add(new("Outfit = C|NONE|BanditFaction|NONE|NONE|NONE|8", LinePlace.First, "Eight percent of bandits"));
        Output.Apply(first, [file]);
        var state = Snapshot();
        Assert.Equal(["!Outfitter_DISTR.ini", "outfitter.json"], state.Keys.Order(StringComparer.Ordinal));

        var second = first.Edit(ChangeSet.For(file, file.Entries[0].Line, 5)).Add(new("Outfit = D|Nazeem", LinePlace.Last));
        Output.Apply(second, [file]);
        Assert.Equal(4, Snapshot().Count);
        Assert.True(Output.Applied.SameAs(second));

        Assert.True(Output.Undo());
        Assert.Equal(state, Snapshot());
        Assert.True(Output.Applied.SameAs(first));
        Assert.True(Output.Undo());
        Assert.Empty(Snapshot());
        Assert.False(Output.CanUndo);
        Assert.Equal(original, File.ReadAllBytes(file.FullPath));
    }

    [Fact]
    public void Preview_reads_as_SPID_would()
    {
        var file = Source("Bandits_DISTR.ini", "Outfit = A|NONE|BanditFaction\r\nOutfit = B|NONE|BanditFaction\r\n");
        var changes = ChangeSet.Empty.Edit(ChangeSet.For(file, file.Entries[0].Line, null)).Add(new("Outfit = C|NONE|BanditFaction", LinePlace.First)).Add(new("Outfit = D|NONE|BanditFaction", LinePlace.Last));
        var files = OutputMod.Preview(OutputMod.Plan(changes, [file]), [file]);
        Assert.Equal(["C", "B", "D"], files.SelectMany(f => f.Entries).Select(e => e.Form.Text));
    }

    [Fact]
    public void Notices_an_updated_source()
    {
        var file = Source("Bandits_DISTR.ini", "Outfit = A|NONE|BanditFaction\r\n");
        Output.Apply(ChangeSet.Empty.Edit(ChangeSet.For(file, file.Entries[0].Line, 5)), [file]);
        Assert.Empty(Output.Outdated([file]));
        File.AppendAllText(file.FullPath, "Outfit = New\r\n");
        Assert.Equal(["Bandits_DISTR.ini"], Output.Outdated([file]));
    }

    private Dictionary<string, string> Snapshot() =>
        Directory.Exists(Output.Folder) ? Directory.EnumerateFiles(Output.Folder).ToDictionary(p => Path.GetFileName(p), p => Convert.ToHexString(File.ReadAllBytes(p))) : [];

    [Fact]
    public void Each_mo2_folder_has_its_own_history()
    {
        Assert.Equal(WorkFolder.HistoryOf(@"C:\MO2\mods"), WorkFolder.HistoryOf(@"c:\mo2\MODS\"));
        Assert.NotEqual(WorkFolder.HistoryOf(@"C:\MO2\mods"), WorkFolder.HistoryOf(@"C:\Other\mods"));
    }

    [Fact]
    public void Only_a_skyrim_instance_is_taken_for_an_mo2_folder()
    {
        var root = Directory.CreateTempSubdirectory("outfitter");
        try
        {
            Assert.False(Settings.IsSkyrim(root.FullName));
            string game = root.CreateSubdirectory("game").FullName, ini = Path.Combine(root.FullName, "ModOrganizer.ini");
            File.WriteAllText(ini, $"[General]\ngamePath={game.Replace(@"\", "/")}\n");
            Assert.False(Settings.IsSkyrim(root.FullName));
            File.WriteAllText(Path.Combine(game, "SkyrimSE.exe"), "");
            Assert.True(Settings.IsSkyrim(root.FullName));
            Assert.Equal(root.FullName, new Settings(root.FullName).FindMo2());
        }
        finally
        {
            root.Delete(true);
        }
    }
}
