using System.Numerics;
using System.Runtime.CompilerServices;
using Outfitter.View3D.Meshes;
using Outfitter.View3D.Textures;

namespace Outfitter.View3D.Drawing;

/// <summary>
/// Draws a scene with the processor alone. Opaque pixels are first only claimed by the nearest
/// triangle, then worked out once each; what is see-through comes last, from back to front.
/// </summary>
public sealed class Renderer
{
    private const int BandRows = 16;
    private const float Near = 2f;

    /// <summary>In parts that fade out (hair, lace), pixels at least this opaque hide what is behind.</summary>
    private const float Solid = 0.85f;

    private struct Triangle
    {
        public int Part, A, B, C;
        public float X, Y, Bx, By, Cx, Cy;       // weights of B and C: (x - X) * Bx + (y - Y) * By...
        public float Za, Zb, Zc;                 // one over the depth
        public float Detail;                     // log2 of texture lengths per pixel, for a texture of 1 x 1
        public short Top, Bottom, Left, Right;
        public bool Back;
    }

    private float[] _depth = [];
    private int[] _owner = [];
    private Triangle[] _triangles = [];

    /// <summary>Draws into 0xAARRGGBB pixels multiplied by their alpha; what nothing covers stays clear.</summary>
    public void Draw(Scene scene, Camera camera, int width, int height, uint[] to, CancellationToken stop = default)
    {
        int pixels = width * height;
        if (_depth.Length < pixels) (_depth, _owner) = (new float[pixels], new int[pixels]);
        Array.Clear(_depth, 0, pixels);
        Array.Fill(_owner, -1, 0, pixels);
        Array.Clear(to, 0, pixels);

        var (eye, right, up, forward) = camera.Axes();
        float scale = height * 0.5f / Camera.Opening;
        var parts = scene.Parts;
        var screens = new Vector3[parts.Count][];
        Parallel.For(0, parts.Count, p =>
        {
            var positions = parts[p].Positions;
            var screen = new Vector3[positions.Length];
            for (int i = 0; i < positions.Length; i++)
            {
                var v = positions[i] - eye;
                float depth = Vector3.Dot(v, forward);
                if (depth < Near) continue;  // left at depth 0: its triangles are dropped
                float inverse = 1 / depth;
                screen[i] = new(width * 0.5f + Vector3.Dot(v, right) * scale * inverse, height * 0.5f - Vector3.Dot(v, up) * scale * inverse, inverse);
            }
            screens[p] = screen;
        });

        int most = parts.Sum(p => p.Triangles.Length / 3);
        if (_triangles.Length < most) _triangles = new Triangle[most];
        int count = 0;
        var seeThrough = new List<int>();
        int bands = (height + BandRows - 1) / BandRows;
        var starts = new int[bands + 1];
        for (int p = 0; p < parts.Count; p++)
        {
            var part = parts[p];
            bool blend = part.Material.Blend || part.Material.IsEffect || part.Material.Alpha < 0.999f;
            for (int i = 0; i + 2 < part.Triangles.Length; i += 3)
            {
                if (!SetUp(part, p, part.Triangles[i], part.Triangles[i + 1], part.Triangles[i + 2], screens[p], width, height, out _triangles[count])) continue;
                for (int band = _triangles[count].Top / BandRows; band <= _triangles[count].Bottom / BandRows; band++) starts[band + 1]++;
                if (blend) seeThrough.Add(count);
                count++;
            }
        }
        for (int i = 0; i < bands; i++) starts[i + 1] += starts[i];
        var listed = new int[starts[bands]];
        var next = starts[..bands];
        for (int i = 0; i < count; i++)
            for (int band = _triangles[i].Top / BandRows; band <= _triangles[i].Bottom / BandRows; band++) listed[next[band]++] = i;
        stop.ThrowIfCancellationRequested();

        var far = new float[count];
        foreach (int i in seeThrough) far[i] = _triangles[i].Za + _triangles[i].Zb + _triangles[i].Zc;
        var order = seeThrough.ToArray();
        Array.Sort(order, (a, b) => far[a] != far[b] ? far[a].CompareTo(far[b]) : a.CompareTo(b));

        var light = new Lights(right, up, forward);
        Parallel.For(0, bands, new ParallelOptions { CancellationToken = stop }, band =>
        {
            int top = band * BandRows, bottom = Math.Min(height, top + BandRows) - 1;
            for (int i = starts[band]; i < starts[band + 1]; i++) Claim(parts, listed[i], top, bottom, width);
            for (int y = top; y <= bottom; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int at = y * width + x, owner = _owner[at];
                    if (owner < 0) continue;
                    ref var t = ref _triangles[owner];
                    var color = Shade(parts[t.Part], in t, x + 0.5f, y + 0.5f, eye, in light, out _);
                    to[at] = Pack(color, 1);
                }
            }
            foreach (int i in order)
            {
                if (_triangles[i].Bottom < top || _triangles[i].Top > bottom) continue;
                Cover(parts, i, top, bottom, width, eye, in light, to);
            }
        });
    }

    private static bool SetUp(Part part, int index, int a, int b, int c, Vector3[] screen, int width, int height, out Triangle t)
    {
        t = default;
        Vector3 pa = screen[a], pb = screen[b], pc = screen[c];
        if (pa.Z <= 0 || pb.Z <= 0 || pc.Z <= 0) return false;
        float abx = pb.X - pa.X, aby = pb.Y - pa.Y, acx = pc.X - pa.X, acy = pc.Y - pa.Y;
        float area = abx * acy - acx * aby;
        if (MathF.Abs(area) < 1e-6f) return false;
        bool back = area > 0;  // the screen's Y goes down: faces turned to us wind the other way
        if (back && !part.Material.DoubleSided && !part.Material.IsEffect && part.Suit is null) return false;

        float left = MathF.Min(pa.X, MathF.Min(pb.X, pc.X)), rightmost = MathF.Max(pa.X, MathF.Max(pb.X, pc.X));
        float top = MathF.Min(pa.Y, MathF.Min(pb.Y, pc.Y)), bottom = MathF.Max(pa.Y, MathF.Max(pb.Y, pc.Y));
        // Pixels count by their middle.
        int x0 = Math.Max(0, (int)MathF.Ceiling(MathF.Max(left, -1) - 0.5f)), x1 = Math.Min(width - 1, (int)MathF.Floor(MathF.Min(rightmost, width + 1) - 0.5f));
        int y0 = Math.Max(0, (int)MathF.Ceiling(MathF.Max(top, -1) - 0.5f)), y1 = Math.Min(height - 1, (int)MathF.Floor(MathF.Min(bottom, height + 1) - 0.5f));
        if (x0 > x1 || y0 > y1) return false;

        float over = 1 / area;
        Vector2 ua = part.Uvs[a], ub = part.Uvs[b] - ua, uc = part.Uvs[c] - ua;
        float texture = MathF.Abs(ub.X * uc.Y - uc.X * ub.Y);
        t = new Triangle
        {
            Part = index, A = a, B = b, C = c, X = pa.X, Y = pa.Y, Bx = acy * over, By = -acx * over, Cx = -aby * over, Cy = abx * over,
            Za = pa.Z, Zb = pb.Z, Zc = pc.Z, Detail = 0.5f * MathF.Log2(MathF.Max(texture, 1e-12f) * MathF.Abs(over)),
            Left = (short)x0, Right = (short)x1, Top = (short)y0, Bottom = (short)y1, Back = back,
        };
        return true;
    }

    /// <summary>The pixels of a row inside a triangle.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static (int From, int To) Row(in Triangle t, float y)
    {
        float dy = y - t.Y, from = t.Left + 0.5f - t.X, to = t.Right + 0.5f - t.X;
        Narrow(t.Bx, dy * t.By, ref from, ref to);
        Narrow(t.Cx, dy * t.Cy, ref from, ref to);
        Narrow(-t.Bx - t.Cx, 1 - dy * (t.By + t.Cy), ref from, ref to);
        if (from > to) return (1, 0);
        return (Math.Max(t.Left, (int)MathF.Ceiling(from + t.X - 0.5f - 1e-3f)), Math.Min(t.Right, (int)MathF.Floor(to + t.X - 0.5f + 1e-3f)));

        // Keeps where slope * x + start is not negative.
        static void Narrow(float slope, float start, ref float from, ref float to)
        {
            if (slope > 1e-12f) from = MathF.Max(from, -start / slope);
            else if (slope < -1e-12f) to = MathF.Min(to, -start / slope);
            else if (start < 0) to = float.MinValue;
        }
    }

    private void Claim(IReadOnlyList<Part> parts, int index, int top, int bottom, int width)
    {
        ref var t = ref _triangles[index];
        var part = parts[t.Part];
        var material = part.Material;
        if (material.IsEffect || material.Alpha < 0.999f) return;
        bool blend = material.Blend;
        if (blend && material.Additive) return;
        bool test = blend || material.Cutout > 0;
        float least = blend ? Solid : material.Cutout / 255f;
        for (int y = Math.Max(top, t.Top), last = Math.Min(bottom, t.Bottom); y <= last; y++)
        {
            var (from, to) = Row(in t, y + 0.5f);
            if (from > to) continue;
            float dy = y + 0.5f - t.Y;
            float slope = t.Bx * (t.Zb - t.Za) + t.Cx * (t.Zc - t.Za);
            float z = t.Za + dy * (t.By * (t.Zb - t.Za) + t.Cy * (t.Zc - t.Za)) + (from + 0.5f - t.X) * slope;
            int at = y * width + from;
            for (int x = from; x <= to; x++, at++, z += slope)
            {
                if (z <= _depth[at]) continue;
                if (test && Opacity(part, in t, x + 0.5f, y + 0.5f) < least) continue;
                _depth[at] = z;
                _owner[at] = index;
            }
        }
    }

    private void Cover(IReadOnlyList<Part> parts, int index, int top, int bottom, int width, Vector3 eye, in Lights light, uint[] pixels)
    {
        ref var t = ref _triangles[index];
        var part = parts[t.Part];
        var material = part.Material;
        float least = Math.Max(material.Cutout, (byte)3) / 255f;
        bool solidDone = material.Blend && !material.Additive && !material.IsEffect && material.Alpha >= 0.999f;
        // Decals lie on the surface below: a hair's breadth in front of it.
        float lift = material.IsDecal ? 1.0005f : 1.00001f;
        for (int y = Math.Max(top, t.Top), last = Math.Min(bottom, t.Bottom); y <= last; y++)
        {
            var (from, to) = Row(in t, y + 0.5f);
            float dy = y + 0.5f - t.Y;
            for (int x = from; x <= to; x++)
            {
                float b = (x + 0.5f - t.X) * t.Bx + dy * t.By, c = (x + 0.5f - t.X) * t.Cx + dy * t.Cy;
                float z = t.Za + b * (t.Zb - t.Za) + c * (t.Zc - t.Za);
                int at = y * width + x;
                if (z * lift < _depth[at]) continue;
                float opacity = Opacity(part, in t, x + 0.5f, y + 0.5f);
                if (opacity < least || (solidDone && opacity >= Solid)) continue;
                var color = Shade(part, in t, x + 0.5f, y + 0.5f, eye, in light, out _);
                pixels[at] = material.Additive ? Add(pixels[at], color * opacity) : Over(pixels[at], color, opacity);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector3 Weights(in Triangle t, float x, float y)
    {
        float b = (x - t.X) * t.Bx + (y - t.Y) * t.By, c = (x - t.X) * t.Cx + (y - t.Y) * t.Cy;
        var w = new Vector3((1 - b - c) * t.Za, b * t.Zb, c * t.Zc);
        return w / (w.X + w.Y + w.Z);
    }

    private static float Opacity(Part part, in Triangle t, float x, float y)
    {
        var material = part.Material;
        var w = Weights(in t, x, y);
        float alpha = material.Alpha;
        if (part.Diffuse is { } diffuse)
        {
            var uv = (part.Uvs[t.A] * w.X + part.Uvs[t.B] * w.Y + part.Uvs[t.C] * w.Z) * material.UvScale + material.UvOffset;
            alpha *= Sample(diffuse, uv, t.Detail).W;
        }
        if (material.UsesVertexAlpha && part.Colors.Length > 0) alpha *= ((part.Colors[t.A] >> 24) * w.X + (part.Colors[t.B] >> 24) * w.Y + (part.Colors[t.C] >> 24) * w.Z) / 255f;
        return alpha;
    }

    /// <summary>A studio around the camera: a key light from the upper left, a softer one from the right, one from behind.</summary>
    private readonly struct Lights(Vector3 right, Vector3 up, Vector3 forward)
    {
        public readonly Vector3 Key = Vector3.Normalize(-right * 0.55f + up * 0.6f - forward), Fill = Vector3.Normalize(right * 0.9f + up * 0.1f - forward * 0.6f), Rim = Vector3.Normalize(right * 0.5f + up * 0.7f + forward * 0.9f);
    }

    private static Vector3 Shade(Part part, in Triangle t, float x, float y, Vector3 eye, in Lights light, out Vector3 normal)
    {
        var material = part.Material;
        var w = Weights(in t, x, y);
        var uv = part.Uvs[t.A] * w.X + part.Uvs[t.B] * w.Y + part.Uvs[t.C] * w.Z;
        var at = uv * material.UvScale + material.UvOffset;
        var texel = part.Diffuse is { } diffuse ? Sample(diffuse, at, t.Detail) : new Vector4(0.6f, 0.6f, 0.6f, 1);
        var color = new Vector3(texel.X, texel.Y, texel.Z);
        if (material.UsesVertexColors && part.Colors.Length > 0) color *= Rgb(part.Colors[t.A]) * w.X + Rgb(part.Colors[t.B]) * w.Y + Rgb(part.Colors[t.C]) * w.Z;
        normal = Vector3.UnitZ;
        if (material.IsEffect) return color * Vector3.Min(material.Emissive, new(2));
        if (part.FaceTint is { } paint)
        {
            var p = Sample(paint, uv, t.Detail);
            color = Overlay(color, new(p.X, p.Y, p.Z));
        }
        else if (part.Tint is { } tint) color = material.ShaderType == Material.HairTint ? color * tint * 2 : Overlay(color, tint);

        var place = part.Positions[t.A] * w.X + part.Positions[t.B] * w.Y + part.Positions[t.C] * w.Z;
        normal = part.Normals[t.A] * w.X + part.Normals[t.B] * w.Y + part.Normals[t.C] * w.Z;
        normal = Vector3.Normalize(normal);
        float shine = 1, suit = part.Suit is { } worn ? Math.Clamp((worn[t.A] * w.X + worn[t.B] * w.Y + worn[t.C] * w.Z - 0.3f) * 10, 0, 1) : 0;
        if (suit > 0) color = Vector3.Lerp(color, new(0.36f, 0.37f, 0.39f), suit);
        if (part.Normal is { } map && suit < 1)
        {
            var bump = Sample(map, at, t.Detail);
            shine = bump.W;
            float nx = bump.X * 2 - 1, ny = bump.Y * 2 - 1, nz = bump.Z * 2 - 1;
            if (material.ModelSpaceNormals)
            {
                var own = new Vector3(nx, nz, ny);
                if (own.LengthSquared() > 0.05f) normal = Vector3.Normalize(own);
            }
            else
            {
                if (bump.Z < 0.02f) nz = MathF.Sqrt(MathF.Max(0, 1 - nx * nx - ny * ny));  // maps with two channels only
                // The directions the texture's axes take on the surface.
                Vector3 pb = part.Positions[t.B] - part.Positions[t.A], pc = part.Positions[t.C] - part.Positions[t.A];
                Vector2 tb = part.Uvs[t.B] - part.Uvs[t.A], tc = part.Uvs[t.C] - part.Uvs[t.A];
                float turn = tb.X * tc.Y - tc.X * tb.Y;
                if (MathF.Abs(turn) > 1e-12f)
                {
                    float sign = MathF.Sign(turn);
                    var across = (pb * tc.Y - pc * tb.Y) * sign;
                    var down = (pc * tb.X - pb * tc.X) * sign;
                    across -= normal * Vector3.Dot(normal, across);
                    down -= normal * Vector3.Dot(normal, down);
                    float la = across.Length(), ld = down.Length();
                    if (la > 1e-9f && ld > 1e-9f) normal = Vector3.Normalize(across * (nx / la) + down * (ny / ld) + normal * MathF.Max(nz, 0.05f));
                }
            }
        }
        var toEye = Vector3.Normalize(eye - place);
        if (t.Back) normal = -normal;

        float key = MathF.Max(0, Vector3.Dot(normal, light.Key)), fill = MathF.Max(0, Vector3.Dot(normal, light.Fill)), rim = MathF.Max(0, Vector3.Dot(normal, light.Rim));
        float ambient = 0.40f + 0.12f * normal.Z;
        var lit = new Vector3(ambient) + new Vector3(0.80f, 0.77f, 0.72f) * key + new Vector3(0.20f, 0.22f, 0.26f) * fill + new Vector3(0.22f) * rim;
        var result = color * lit;
        if (material.HasSpecular)
        {
            if (part.Specular is { } spots) shine = Sample(spots, at, t.Detail).X * (1 - suit);
            var half = Vector3.Normalize(light.Key + toEye);
            float power = MathF.Pow(MathF.Max(0, Vector3.Dot(normal, half)), Math.Clamp(material.Glossiness, 2, 500));
            result += material.Specular * (MathF.Min(material.SpecularStrength, 4) * shine * power * 0.55f);
        }
        if (material.ReflectsSurroundings && material.EnvironmentScale > 0)
        {
            float amount = part.EnvironmentMask is { } mask ? Sample(mask, at, t.Detail).X : shine;
            var mirrored = Vector3.Reflect(-toEye, normal);
            // Light above, a dark horizon, a grey floor: enough for metal to read as metal.
            float seen = mirrored.Z > 0 ? 0.12f + 0.75f * mirrored.Z * mirrored.Z : 0.12f - 0.18f * mirrored.Z;
            seen += 0.5f * MathF.Pow(MathF.Max(0, Vector3.Dot(mirrored, light.Key)), 6);
            result += (color * 0.7f + new Vector3(0.3f)) * (amount * MathF.Min(material.EnvironmentScale, 2) * seen);
        }
        if (material.OwnLight) result += color * Vector3.Min(material.Emissive, Vector3.One) * 0.5f;
        return result;

        static Vector3 Rgb(uint c) => new((c & 0xFF) / 255f, (c >> 8 & 0xFF) / 255f, (c >> 16 & 0xFF) / 255f);

        // How the game lays a tint on skin.
        static Vector3 Overlay(Vector3 c, Vector3 tint)
        {
            var twice = tint * c * 2;
            return c * c + twice - twice * c;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 Sample(Texture texture, Vector2 uv, float detail)
    {
        var levels = texture.Levels;
        float exact = detail + 0.5f * MathF.Log2((float)levels[0].Width * levels[0].Height);
        ref readonly var level = ref levels[Math.Clamp((int)(exact + 0.5f), 0, levels.Length - 1)];
        float u = (uv.X - MathF.Floor(uv.X)) * level.Width - 0.5f, v = (uv.Y - MathF.Floor(uv.Y)) * level.Height - 0.5f;
        int x = (int)MathF.Floor(u), y = (int)MathF.Floor(v);
        float fx = u - x, fy = v - y;
        int x0 = x < 0 ? level.Width - 1 : Math.Min(x, level.Width - 1), x1 = x + 1 >= level.Width ? 0 : x + 1;
        int y0 = (y < 0 ? level.Height - 1 : Math.Min(y, level.Height - 1)) * level.Width, y1 = (y + 1 >= level.Height ? 0 : y + 1) * level.Width;
        var p = level.Pixels;
        var above = Vector4.Lerp(Unpack(p[y0 + x0]), Unpack(p[y0 + x1]), fx);
        var below = Vector4.Lerp(Unpack(p[y1 + x0]), Unpack(p[y1 + x1]), fx);
        return Vector4.Lerp(above, below, fy) * (1 / 255f);

        static Vector4 Unpack(uint c) => new(c & 0xFF, c >> 8 & 0xFF, c >> 16 & 0xFF, c >> 24);
    }

    private static uint Pack(Vector3 color, float alpha)
    {
        var c = Vector3.Clamp(color * alpha, Vector3.Zero, Vector3.One) * 255 + new Vector3(0.5f);
        return (uint)(alpha * 255 + 0.5f) << 24 | (uint)c.X << 16 | (uint)c.Y << 8 | (uint)c.Z;
    }

    private static uint Over(uint below, Vector3 color, float alpha)
    {
        alpha = Math.Clamp(alpha, 0, 1);
        var c = Vector3.Clamp(color, Vector3.Zero, Vector3.One) * alpha * 255 + new Vector3(below >> 16 & 0xFF, below >> 8 & 0xFF, below & 0xFF) * (1 - alpha) + new Vector3(0.5f);
        float a = alpha * 255 + (below >> 24) * (1 - alpha) + 0.5f;
        return (uint)Math.Min(a, 255) << 24 | (uint)Math.Min(c.X, 255) << 16 | (uint)Math.Min(c.Y, 255) << 8 | (uint)Math.Min(c.Z, 255);
    }

    private static uint Add(uint below, Vector3 color)
    {
        var c = Vector3.Min(Vector3.Max(color, Vector3.Zero) * 255 + new Vector3(below >> 16 & 0xFF, below >> 8 & 0xFF, below & 0xFF), new(255));
        uint most = (uint)Math.Max(c.X, Math.Max(c.Y, c.Z));
        return Math.Max(below >> 24, most) << 24 | (uint)c.X << 16 | (uint)c.Y << 8 | (uint)c.Z;
    }

    /// <summary>Half the size, each pixel the average of four: how edges are smoothed.</summary>
    public static void Halve(uint[] from, int width, int height, uint[] to)
    {
        int across = width / 2;
        Parallel.For(0, height / 2, y =>
        {
            for (int x = 0; x < across; x++)
            {
                int at = y * 2 * width + x * 2;
                uint a = from[at], b = from[at + 1], c = from[at + width], d = from[at + width + 1];
                uint even = ((a & 0xFF00FF) + (b & 0xFF00FF) + (c & 0xFF00FF) + (d & 0xFF00FF) + 0x20002) >> 2;
                uint odd = ((a >> 8 & 0xFF00FF) + (b >> 8 & 0xFF00FF) + (c >> 8 & 0xFF00FF) + (d >> 8 & 0xFF00FF) + 0x20002) >> 2;
                to[y * across + x] = (even & 0xFF00FF) | (odd & 0xFF00FF) << 8;
            }
        });
    }
}
