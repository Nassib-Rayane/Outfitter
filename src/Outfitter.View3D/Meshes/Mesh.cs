using System.Numerics;

namespace Outfitter.View3D.Meshes;

/// <summary>A mesh file: its nodes, and the shapes to draw.</summary>
public sealed class Mesh
{
    public required IReadOnlyList<MeshNode> Nodes { get; init; }
    public required IReadOnlyList<Shape> Shapes { get; init; }
}

/// <param name="Local">Relative to the parent. Matrices multiply row vectors, as System.Numerics does.</param>
/// <param name="Parent">Index of the parent node, -1 for a root.</param>
public sealed record MeshNode(string Name, Matrix4x4 Local, int Parent);

public sealed class Shape
{
    public required string Name { get; init; }

    /// <summary>Its number among the file's shapes, by which texture swaps know it.</summary>
    public required int Index { get; init; }
    public required Vector3[] Positions { get; init; }

    /// <summary>Empty when the file has none.</summary>
    public required Vector3[] Normals { get; init; }
    public required Vector2[] Uvs { get; init; }

    /// <summary>0xAABBGGRR, or empty.</summary>
    public required uint[] Colors { get; init; }
    public required int[] Triangles { get; init; }

    /// <summary>The part of the body each triangle covers, by slot number; empty when the shape does not say.</summary>
    public required ushort[] Parts { get; init; }
    public required Matrix4x4 ToRoot { get; init; }
    public Skin? Skin { get; init; }
    public required Material Material { get; init; }
}

/// <param name="Bones">Indices of the mesh's nodes.</param>
/// <param name="ToBone">From the shape to each bone, in the pose it was made in.</param>
/// <param name="Of">Four bones per vertex, as indices in <paramref name="Bones"/>.</param>
/// <param name="Weights">Four weights per vertex.</param>
public sealed record Skin(int[] Bones, Matrix4x4[] ToBone, ushort[] Of, float[] Weights);

public sealed record Material
{
    public string?[] Textures { get; init; } = new string?[9];
    public uint ShaderType { get; init; }
    public uint Flags1 { get; init; }
    public uint Flags2 { get; init; }
    public Vector2 UvOffset { get; init; }
    public Vector2 UvScale { get; init; } = Vector2.One;
    public Vector3 Emissive { get; init; }
    public Vector3 Specular { get; init; } = Vector3.One;
    public float SpecularStrength { get; init; }
    public float Glossiness { get; init; } = 30;
    public float Alpha { get; init; } = 1;
    public float EnvironmentScale { get; init; }

    /// <summary>Skin or hair color, for shaders that have one.</summary>
    public Vector3? Tint { get; init; }
    public bool Blend { get; init; }

    /// <summary>Whether what is blended adds light instead of covering.</summary>
    public bool Additive { get; init; }

    /// <summary>Pixels with less alpha are left out; 0 for none.</summary>
    public byte Cutout { get; init; }

    /// <summary>A glow or a mist rather than a surface.</summary>
    public bool IsEffect { get; init; }

    public const uint EnvironmentMap = 1, Face = 4, SkinTint = 5, HairTint = 6, Eye = 16;

    public bool HasSpecular => (Flags1 & 1) != 0;
    public bool UsesVertexAlpha => (Flags1 & 1 << 3) != 0;
    public bool ReflectsSurroundings => (Flags1 & (1 << 7 | 1 << 17)) != 0;
    public bool ModelSpaceNormals => (Flags1 & 1 << 12) != 0;
    public bool OwnLight => (Flags1 & 1 << 22) != 0;
    public bool IsDecal => (Flags1 & 3 << 26) != 0;
    public bool DoubleSided => (Flags2 & 1 << 4) != 0;
    public bool UsesVertexColors => (Flags2 & 1 << 5) != 0;
}
