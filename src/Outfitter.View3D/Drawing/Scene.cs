using System.Numerics;
using Outfitter.View3D.Meshes;
using Outfitter.View3D.Textures;

namespace Outfitter.View3D.Drawing;

/// <summary>A shape where it stands on the wearer, with the textures it is drawn with.</summary>
public sealed class Part
{
    public required string Name { get; init; }
    public required Vector3[] Positions { get; init; }
    public required Vector3[] Normals { get; init; }
    public required Vector2[] Uvs { get; init; }
    public required uint[] Colors { get; init; }
    public required int[] Triangles { get; init; }
    public required Material Material { get; init; }
    public Texture? Diffuse { get; init; }
    public Texture? Normal { get; init; }

    /// <summary>How much each spot shines, for skin; clothes keep that in the normal map.</summary>
    public Texture? Specular { get; init; }
    public Texture? EnvironmentMask { get; init; }

    /// <summary>Make-up and skin tone painted over a face.</summary>
    public Texture? FaceTint { get; init; }
    public Vector3? Tint { get; init; }

    /// <summary>
    /// For skin: how far each vertex belongs to the trunk, drawn under a plain grey suit. What an
    /// outfit leaves bare then reads as such, and nobody is shown naked.
    /// </summary>
    public float[]? Suit { get; init; }

    /// <summary>Normals of a vertex list without any, from the faces around each vertex.</summary>
    public static Vector3[] SmoothNormals(Vector3[] positions, int[] triangles)
    {
        var normals = new Vector3[positions.Length];
        for (int i = 0; i + 2 < triangles.Length; i += 3)
        {
            var a = positions[triangles[i]];
            var face = Vector3.Cross(positions[triangles[i + 1]] - a, positions[triangles[i + 2]] - a);
            for (int k = 0; k < 3; k++) normals[triangles[i + k]] += face;
        }
        for (int i = 0; i < normals.Length; i++) normals[i] = normals[i].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[i]) : Vector3.UnitZ;
        return normals;
    }
}

public sealed class Scene
{
    public required IReadOnlyList<Part> Parts { get; init; }
    public Vector3 Low { get; }
    public Vector3 High { get; }
    public int Triangles => Parts.Sum(p => p.Triangles.Length / 3);

    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]
    public Scene(IReadOnlyList<Part> parts)
    {
        Parts = parts;
        (Low, High) = (new(float.MaxValue), new(float.MinValue));
        foreach (var part in parts)
        {
            foreach (int v in part.Triangles)
            {
                Low = Vector3.Min(Low, part.Positions[v]);
                High = Vector3.Max(High, part.Positions[v]);
            }
        }
        if (Low.X > High.X) (Low, High) = (new(-30, -10, 0), new(30, 10, 128));
    }
}

/// <summary>Turns around a point; angles in radians. At 0, it faces an NPC.</summary>
public readonly record struct Camera(Vector3 Target, float Distance, float Turn, float Tilt)
{
    /// <summary>Half the height seen, at a distance of 1.</summary>
    public const float Opening = 0.23f;

    /// <summary>The whole scene, from the front.</summary>
    public static Camera Whole(Scene scene, float aspect)
    {
        var size = scene.High - scene.Low;
        float half = Math.Max(size.Z, Math.Max(size.X, size.Y) / Math.Max(0.1f, aspect)) * 0.53f;
        return new((scene.Low + scene.High) / 2, half / Opening + size.Y / 2, 0, 0.05f);
    }

    public (Vector3 Eye, Vector3 Right, Vector3 Up, Vector3 Forward) Axes()
    {
        // NPCs look towards +Y, with Z up.
        var back = new Vector3(MathF.Sin(Turn) * MathF.Cos(Tilt), MathF.Cos(Turn) * MathF.Cos(Tilt), MathF.Sin(Tilt));
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, back));
        return (Target + back * Distance, right, Vector3.Cross(back, right), -back);
    }
}
