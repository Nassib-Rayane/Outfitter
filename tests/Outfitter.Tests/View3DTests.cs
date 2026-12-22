using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Outfitter.Core.World;
using Outfitter.View3D;
using Outfitter.View3D.Drawing;
using Outfitter.View3D.Meshes;
using Outfitter.View3D.Textures;

namespace Outfitter.Tests;

public class View3DTests
{
    private static Material Plain => new() { };

    /// <summary>A square facing +Y, as an NPC does, at some depth.</summary>
    private static Part Square(float y, uint color, bool away = false, float size = 10) => new()
    {
        Name = "square", Material = Plain, Uvs = new Vector2[4], Colors = [],
        Positions = [new(-size, y, -size), new(size, y, -size), new(size, y, size), new(-size, y, size)],
        Normals = [.. Enumerable.Repeat(away ? -Vector3.UnitY : Vector3.UnitY, 4)],
        Triangles = away ? [0, 1, 2, 0, 2, 3] : [0, 2, 1, 0, 3, 2],
        Diffuse = new Texture([new(1, 1, [color])]),
    };

    private static uint Middle(params Part[] parts)
    {
        var pixels = new uint[64 * 64];
        var scene = new Scene(parts);
        new Renderer().Draw(scene, Camera.Whole(scene, 1), 64, 64, pixels);
        return pixels[32 * 64 + 32];
    }

    private const uint Red = 0xFF0000FF, Blue = 0xFFFF0000;  // 0xAABBGGRR

    [Fact]
    public void WhatIsInFrontHidesWhatIsBehind()
    {
        uint seen = Middle(Square(0, Blue), Square(5, Red));
        Assert.True((seen >> 16 & 0xFF) > 100 && (seen & 0xFF) < 20, $"{seen:X8}");
        Assert.Equal(seen, Middle(Square(5, Red), Square(0, Blue)));
    }

    [Fact]
    public void FacesTurnedAwayAreNotDrawn() => Assert.Equal(0u, Middle(Square(0, Red, away: true)));

    [Fact]
    public void ABoneThatIsNotKnownCountsAsTheTrunk()
    {
        var mesh = new Mesh
        {
            Nodes = [new("NPC L Thigh [LThg]", Matrix4x4.Identity, -1), new("Some new bone", Matrix4x4.Identity, -1)],
            Shapes = [],
        };
        var shape = new Shape
        {
            Name = "body", Index = 0, Positions = new Vector3[2], Normals = [], Uvs = [], Colors = [], Triangles = [], Parts = [], ToRoot = Matrix4x4.Identity, Material = Plain,
            Skin = new([0, 1], [Matrix4x4.Identity, Matrix4x4.Identity], [0, 0, 0, 0, 1, 0, 0, 0], [1, 0, 0, 0, 1, 0, 0, 0]),
        };
        Assert.Equal([0f, 1f], Dresser.Trunk(shape, mesh));
    }

    /// <summary>A flat sheet with a small bump in it, and maybe a hole.</summary>
    private static Mannequin.Body Sheet(bool hole)
    {
        const int Side = 41;
        var positions = new Vector3[Side * Side];
        for (int i = 0; i < positions.Length; i++)
        {
            float x = (i % Side - Side / 2) * 0.5f, z = (i / Side - Side / 2) * 0.5f;
            positions[i] = new(x, MathF.Max(0, 1 - MathF.Sqrt(x * x + z * z)), z);
        }
        var triangles = new List<int>();
        for (int row = 0; row < Side - 1; row++)
        {
            for (int column = 0; column < Side - 1; column++)
            {
                if (hole && row == 5 && column == Side / 2) continue;
                int at = row * Side + column;
                triangles.AddRange([at, at + Side + 1, at + 1, at, at + Side, at + Side + 1]);
            }
        }
        return new(positions, [.. Enumerable.Repeat(Vector3.UnitY, positions.Length)], new Vector2[positions.Length], [], [.. triangles], [.. Enumerable.Repeat(1f, positions.Length)]);
    }

    [Fact]
    public void TheMannequinHasNoSmallDetail()
    {
        var before = Sheet(hole: false);
        var after = Mannequin.Iron(before);
        Assert.Equal(1, before.Positions.Max(p => p.Y));
        Assert.InRange(after.Positions.Max(p => p.Y), 0, 0.2f);
        Assert.Equal(before.Positions[0], after.Positions[0]);  // the rim stays
    }

    [Fact]
    public void TheMannequinHasNoSmallHole()
    {
        var before = Sheet(hole: true);
        var after = Mannequin.Iron(before);
        Assert.Equal(before.Positions.Length + 1, after.Positions.Length);
        Assert.Equal(before.Triangles.Length + 12, after.Triangles.Length);
    }

    /// <summary>As in LE meshes, where each part has its own numbers for its vertices.</summary>
    [Fact]
    public void ReadsEveryPartOfAnOldMesh()
    {
        using var block = new MemoryStream();
        var to = new BinaryWriter(block);
        to.Write(2);
        foreach (ushort first in new ushort[] { 0, 3 })
        {
            foreach (ushort number in new ushort[] { 3, 1, 1, 0, 4, 0 }) to.Write(number);  // vertices, triangles, bones, strips, weights, the bone
            to.Write((byte)1);
            for (int i = 0; i < 3; i++) to.Write((ushort)(first + i));
            to.Write((byte)1);
            to.Write(new byte[3 * 4 * 4]);
            to.Write((byte)1);
            foreach (ushort vertex in new ushort[] { 0, 1, 2 }) to.Write(vertex);
            to.Write((byte)1);
            to.Write(new byte[3 * 4]);
            to.Write((ushort)0);
        }
        var geometry = new MeshReader.Geometry();
        geometry.Reset(6);
        MeshReader.ReadPartitions(block.ToArray(), legacy: true, [32, 38], geometry);
        Assert.Equal([0, 1, 2, 3, 4, 5], geometry.Triangles);
        Assert.Equal([(ushort)32, (ushort)38], geometry.Parts);
    }

    [Theory]
    [InlineData("NordRace", false, true)]
    [InlineData("NordRace", true, false)]
    [InlineData("MyChildRace", false, false)]
    public void ChildrenAreNeverShown(string race, bool child, bool shown) =>
        Assert.Equal(shown, Dresser.IsAdult(new RaceRecord(default, race, null, [], child, default)));

    [Fact]
    public void ARaceThatIsNotKnownIsNotShown() => Assert.False(Dresser.IsAdult(null));
}

public class ModPagesTests
{
    [Theory]
    [InlineData("https://www.nexusmods.com/skyrimspecialedition/mods/1234", "[General]", "gameName=SkyrimSE", "modid=1234")]
    [InlineData("https://www.nexusmods.com/skyrim/mods/77", "[General]", "gameName=Skyrim", "modid=77")]
    [InlineData("https://example.com/mine", "[General]", "modid=1234", "hasCustomURL=true", "url=https://example.com/mine")]
    [InlineData("https://www.nexusmods.com/skyrimspecialedition/mods/5", "[General]", "modid=5", "hasCustomURL=true", "url=file:///C:/Windows/notepad.exe")]
    [InlineData(null, "[General]", "modid=0")]
    [InlineData(null, "[General]", "modid=-1")]
    [InlineData(null)]
    public void ReadsThePageOfAMod(string? page, params string[] meta) => Assert.Equal(page, ModPages.FromMeta(meta)?.AbsoluteUri);

    [Fact]
    public void AnNpcFromAListIsShownAsOneTheGamePicks()
    {
        var game = new TestWorld();
        foreach (var (name, race) in new[] { ("Nord1", "NordRace"), ("Nord2", "NordRace"), ("Orc", "OrcRace") }) game.Npc(name, race: race, outfit: name == "Nord2" ? "OutfitB" : "Default");
        game.Npc("Late", level: 20);
        game.List("Bandits", (1, "Nord1"), (1, "Nord2"), (1, "Orc"), (20, "Late"));
        game.List("Nobody");
        var bandit = game.Npc("LvlBandit", race: "FoxRace", template: "Bandits");
        var lost = game.Npc("LvlNobody", race: "FoxRace", template: "Nobody");
        var fox = game.Npc("Fox", race: "FoxRace");
        var layers = game.Layers();

        Assert.Equal(["Nord1", "Nord2", "Orc"], Bodies(bandit, "OutfitA").Order());
        Assert.Equal(["Nord2"], Bodies(bandit, "OutfitB"));
        Assert.Equal(["Nord1", "Nord2"], Bodies(bandit, "NordOnly").Order());
        Assert.Equal(["Late"], Bodies(bandit, "OutfitA", 20));
        Assert.Equal(["Late"], Bodies(bandit, "OutfitA", 1, v => v.Traits.EditorId == "Late"));
        Assert.Empty(Bodies(lost, "OutfitA"));
        Assert.Equal(["Fox"], Bodies(fox, "OutfitA"));

        IEnumerable<string?> Bodies(FormKey npc, string outfit, int level = 1, Func<NpcVariant, bool>? only = null) =>
            Wearers.Of(layers, layers.Npcs[npc], game.Key(outfit), level, only is null ? null : new VariantBuilder(layers.Npcs, layers.World.NpcLists, null).Of(layers.Npcs[npc]).Where(only)).Select(w => w.Body.EditorId);
    }
}
