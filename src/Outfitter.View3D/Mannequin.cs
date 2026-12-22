using System.Numerics;

namespace Outfitter.View3D;

/// <summary>Turns the trunk of a bare body into that of a tailor's dummy: no detail, no holes.</summary>
internal static class Mannequin
{
    /// <summary>What is smaller than this disappears, in game units (a body is about 128 tall).</summary>
    private const float Reach = 3.5f;
    private const float LargestHole = 5f;

    internal sealed record Body(Vector3[] Positions, Vector3[] Normals, Vector2[] Uvs, uint[] Colors, int[] Triangles, float[] Suit);

    public static Body Iron(Body body)
    {
        // Vertices are doubled where the texture is cut: those must move together.
        var first = new Dictionary<Vector3, int>(body.Positions.Length);
        var same = new int[body.Positions.Length];
        for (int i = 0; i < same.Length; i++) same[i] = first.TryGetValue(body.Positions[i], out int known) ? known : first[body.Positions[i]] = i;
        var open = OpenEdges(body, same);
        if (Close(body, open) is { } closed)
        {
            same = [.. same, .. Enumerable.Range(same.Length, closed.Positions.Length - same.Length)];
            (body, open) = (closed, OpenEdges(closed, same));
        }

        var (positions, triangles, suit) = (body.Positions, body.Triangles, body.Suit);
        var (area, facing) = (new float[positions.Length], new Vector3[positions.Length]);
        Faces(positions, triangles, same, (v, face) => (area[v], facing[v]) = (area[v] + face.Length(), facing[v] + face));
        var cells = new Dictionary<(int, int, int), List<int>>();
        for (int i = 0; i < positions.Length; i++)
        {
            if (area[i] <= 0) continue;
            facing[i] = facing[i].LengthSquared() > 1e-12f ? Vector3.Normalize(facing[i]) : default;
            var key = Cell(positions[i]);
            if (!cells.TryGetValue(key, out var list)) cells[key] = list = [];
            list.Add(i);
        }

        // The rims left open (neck, wrists, cuts made for an outfit) have to keep meeting what is next to them.
        var rims = open.Keys.Select(v => positions[v]).ToArray();
        var ironed = (Vector3[])positions.Clone();
        Parallel.For(0, positions.Length, i =>
        {
            if (area[i] <= 0 || suit[i] <= 0) return;
            var here = positions[i];
            float keep = Reach * Reach;
            foreach (var rim in rims) keep = MathF.Min(keep, Vector3.DistanceSquared(rim, here));
            var (x, y, z) = Cell(here);
            Vector3 sum = default;
            float total = 0;
            for (int n = 0; n < 27; n++)
            {
                if (!cells.TryGetValue((x + n % 3 - 1, y + n / 3 % 3 - 1, z + n / 9 - 1), out var near)) continue;
                foreach (int other in near)
                {
                    float distance = Vector3.DistanceSquared(positions[other], here) / (Reach * Reach);
                    if (distance >= 1 || Vector3.Dot(facing[other], facing[i]) < -0.2f) continue;
                    float weight = (1 - distance) * area[other];
                    (sum, total) = (sum + positions[other] * weight, total + weight);
                }
            }
            if (total > 0) ironed[i] = Vector3.Lerp(here, sum / total, Math.Clamp(suit[i] * 1.5f, 0, 1) * MathF.Sqrt(keep) / Reach);
        });
        for (int i = 0; i < ironed.Length; i++) ironed[i] = ironed[same[i]];

        var turned = new Vector3[positions.Length];
        Faces(ironed, triangles, same, (v, face) => turned[v] += face);
        var normals = (Vector3[])body.Normals.Clone();
        for (int i = 0; i < normals.Length; i++)
        {
            var normal = turned[same[i]];
            if (suit[i] > 0 && normal.LengthSquared() > 1e-12f) normals[i] = Vector3.Normalize(Vector3.Lerp(normals[i], Vector3.Normalize(normal), Math.Clamp(suit[i] * 2, 0, 1)));
        }
        return body with { Positions = ironed, Normals = normals };

        static (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / Reach), (int)MathF.Floor(p.Y / Reach), (int)MathF.Floor(p.Z / Reach));
    }

    private static void Faces(Vector3[] positions, int[] triangles, int[] same, Action<int, Vector3> each)
    {
        for (int i = 0; i + 2 < triangles.Length; i += 3)
        {
            var a = positions[triangles[i]];
            var face = Vector3.Cross(positions[triangles[i + 1]] - a, positions[triangles[i + 2]] - a);
            for (int k = 0; k < 3; k++) each(same[triangles[i + k]], face);
        }
    }

    /// <summary>For each vertex on a rim, the next one along it.</summary>
    private static Dictionary<int, int> OpenEdges(Body body, int[] same)
    {
        var edges = new HashSet<(int, int)>();
        for (int i = 0; i + 2 < body.Triangles.Length; i += 3)
            for (int k = 0; k < 3; k++) edges.Add((same[body.Triangles[i + k]], same[body.Triangles[i + (k + 1) % 3]]));
        var next = new Dictionary<int, int>();
        foreach (var (a, b) in edges) if (a != b && !edges.Contains((b, a))) next[a] = b;
        return next;
    }

    /// <summary>Closes the small holes low on the trunk, where bodies have a part of their own.</summary>
    private static Body? Close(Body body, Dictionary<int, int> open)
    {
        float middle = 0, total = 0;
        for (int i = 0; i < body.Suit.Length; i++) (middle, total) = (middle + body.Positions[i].Z * body.Suit[i], total + body.Suit[i]);
        if (total <= 0) return null;
        middle /= total;

        var (positions, normals, uvs, colors, triangles, suit) = (body.Positions.ToList(), body.Normals.ToList(), body.Uvs.ToList(), body.Colors.ToList(), body.Triangles.ToList(), body.Suit.ToList());
        var seen = new HashSet<int>();
        foreach (int start in open.Keys)
        {
            var loop = new List<int>();
            int at = start;
            while (seen.Add(at))
            {
                loop.Add(at);
                if (!open.TryGetValue(at, out at)) break;
            }
            if (loop.Count < 3 || at != start) continue;
            var center = loop.Aggregate(Vector3.Zero, (sum, v) => sum + body.Positions[v]) / loop.Count;
            if (center.Z > middle || loop.Average(v => body.Suit[v]) < 0.4f || loop.Max(v => Vector3.Distance(body.Positions[v], center)) > LargestHole) continue;
            int tip = positions.Count;
            positions.Add(center);
            normals.Add(body.Normals[loop[0]]);
            uvs.Add(body.Uvs[loop[0]]);
            if (colors.Count > 0) colors.Add(0xFFFFFFFF);
            suit.Add(1);
            foreach (int v in loop) triangles.AddRange([open[v], v, tip]);
        }
        return positions.Count == body.Positions.Length ? null : new([.. positions], [.. normals], [.. uvs], [.. colors], [.. triangles], [.. suit]);
    }
}
