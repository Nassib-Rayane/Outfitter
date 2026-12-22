using Outfitter.Core.Spid;

namespace Outfitter.Tests;

public class SpidParserTests
{
    private static SpidFile Parse(params string[] lines) => SpidParser.Parse("Test_DISTR.ini", "Test", @"C:\Test_DISTR.ini", string.Join("\r\n", lines));

    private static SpidEntry One(string line) => Assert.Single(Parse(line).Entries);

    [Fact]
    public void Reads_every_section()
    {
        var e = One("Outfit = 0x800~Mod.esp|ActorTypeNPC+Bandit,-Nazeem,*Chief,Lydia|0x1BCC0~Skyrim.esm,-Dawnguard.esm|5/20,14(50/100)|F/-U|1|12.5");
        Assert.Equal(SpidType.Outfit, e.Type);
        Assert.Equal(0x800u, e.Form.Id);
        Assert.Equal("Mod.esp", e.Form.Plugin);
        Assert.Equal(["ActorTypeNPC", "Bandit"], e.Strings.All);
        Assert.Equal(["Nazeem"], e.Strings.Not);
        Assert.Equal(["Chief"], e.Strings.Any);
        Assert.Equal(["Lydia"], e.Strings.Match);
        Assert.Equal(0x1BCC0u, Assert.Single(e.Forms.Match).Id);
        Assert.True(Assert.Single(e.Forms.Not).IsPluginOnly);
        Assert.Equal(new LevelRange(5, 20), e.Levels.Actor);
        Assert.Equal(new SkillRange(14, new(50, 100), false), Assert.Single(e.Levels.Skills));
        Assert.True(e.Traits.Female);
        Assert.False(e.Traits.Unique);
        Assert.Equal(12.5, e.Percent);
    }

    [Theory]
    [InlineData("Outfit = A", 100, false)]
    [InlineData("Outfit = A|NONE|NONE|NONE|NONE|NONE|NONE", 100, false)]
    [InlineData("Outfit = A|NONE|NONE|NONE|NONE|NONE|5", 5, false)]
    [InlineData("Outfit = A|NONE|NONE|NONE|NONE|NONE|40!", 40, true)]
    [InlineData("Outfit = A|NONE|NONE|NONE|NONE|NONE|0.9", 0.9, false)]
    public void Reads_the_chance(string line, double percent, bool deterministic)
    {
        var e = One(line);
        Assert.Equal(percent, e.Percent, 6);
        Assert.Equal(deterministic, e.Deterministic);
    }

    [Theory]
    [InlineData("0x00012345 - Skyrim.esm | ActorTypeNPC , Bandit", "0x12345~Skyrim.esm|ActorTypeNPC,Bandit")]
    [InlineData("0x800~Mod - With Dash.esp|A", "0x800~Mod - With Dash.esp|A")]
    [InlineData("Already|clean,line", "Already|clean,line")]
    public void Sanitizes_as_SPID_does(string text, string expected) => Assert.Equal(expected, SpidParser.Sanitize(text));

    [Fact]
    public void Final_outfits_come_first_then_file_order()
    {
        var file = Parse("Outfit = A", "Outfit = B", "FinalOutfit = C", "Keyword = K");
        Assert.Equal(["C", "K", "A", "B"], file.Entries.Select(e => e.Form.Text));
        Assert.True(file.Entries[0].Final);
    }

    [Theory]
    [InlineData("outfit = A", "case")]
    [InlineData("Outfitt = A", "not something SPID distributes")]
    [InlineData("Outfit = A|a|b|1|F|1|5|too much", "too many")]
    [InlineData("Outfit = A|NONE|NONE|Requirements - Level", "should be a number")]
    [InlineData("Outfit = |ActorTypeNPC", "names nothing")]
    public void Rejects_what_SPID_rejects(string line, string why)
    {
        var file = Parse(line);
        Assert.Empty(file.Entries);
        Assert.Contains(why, Assert.Single(file.Rejected).Reason);
    }

    [Fact]
    public void Comments_and_lines_below_a_section_do_not_count()
    {
        var file = Parse("; Outfit = A", "# Outfit = B", "", "Outfit = C", "[General]", "Outfit = D");
        Assert.Equal("C", Assert.Single(file.Entries).Form.Text);
        Assert.Equal(6, Assert.Single(file.Rejected).Line.Number);
    }

    [Fact]
    public void Says_when_a_filter_cannot_do_what_its_author_wants()
    {
        Assert.Contains("next section", Assert.Single(One("Outfit = A|TypeMage,-0x1C19F").Remarks));
        Assert.Contains("separated by '/'", Assert.Single(One("Outfit = A|NONE|NONE|NONE|-U,-T").Remarks));
    }

    [Fact]
    public void Reads_exclusive_groups_and_linked_lines()
    {
        var file = Parse("ExclusiveGroup = Skill|isMaster,isExpert,-isNovice", "LinkedKeyword = K|0x800~A.esp,0x801~A.esp|1|50");
        var group = Assert.Single(file.Groups);
        Assert.Equal(2, group.Forms.Count);
        Assert.Single(group.Excluded);
        var linked = Assert.Single(file.Entries);
        Assert.Equal(SpidFamily.Linked, linked.Family);
        Assert.Equal(2, linked.Forms.Match.Count);
        Assert.Equal(50, linked.Percent);
    }
}
