using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using Stt.Nif;

namespace Outfitter.View3D.Meshes;

/// <summary>Reads what is needed to draw a NIF of Skyrim, SE (BSTriShape) or LE (NiTriShape).</summary>
public static class MeshReader
{
    private const int MaxDepth = 64;

    public static Mesh Read(byte[] file)
    {
        var nif = NifFile.Read(file);
        var nodes = new List<MeshNode>();
        var worlds = new List<Matrix4x4>();
        var nodeOf = new Dictionary<int, int>();
        var shapes = new List<(int Block, Matrix4x4 World)>();
        foreach (int root in nif.Roots) Walk(root, -1, Matrix4x4.Identity, 0);

        // Texture swaps count the shapes in the order of the file, not of the tree.
        var numbers = Enumerable.Range(0, nif.BlockCount).Where(i => NifLayout.IsShape(nif.TypeOf(i))).Select((block, number) => (block, number)).ToDictionary(p => p.block, p => p.number);
        return new Mesh { Nodes = nodes, Shapes = [.. shapes.Select(s => ReadShape(nif, s.Block, numbers[s.Block], s.World, nodeOf)).OfType<Shape>()] };

        void Walk(int block, int parent, Matrix4x4 above, int depth)
        {
            if (block < 0 || block >= nif.BlockCount || depth > MaxDepth || nodeOf.ContainsKey(block)) return;
            string type = nif.TypeOf(block);
            bool shape = NifLayout.IsShape(type);
            if (!shape && !NifLayout.NodeTypes.Contains(type)) return;
            var data = nif.Blocks[block];
            var (flags, local) = Placement(data);
            var world = local * above;
            if (shape)
            {
                if ((flags & 1) == 0) shapes.Add((block, world));  // bit 0: hidden
                return;
            }
            nodeOf[block] = nodes.Count;
            int own = nodes.Count;
            nodes.Add(new(nif.NameOf(block), local, parent));
            worlds.Add(world);
            foreach (int child in NifLayout.ReadChildren(data)) Walk(child, own, world, depth + 1);
        }
    }

    private static (uint Flags, Matrix4x4 Local) Placement(byte[] block)
    {
        int at = NifLayout.AvObjectEnd(block) - 4 - 4 - 36 - 12 - 4;
        var r = new Reader(block, at);
        uint flags = r.UInt();
        var move = r.Vector3();
        var turn = r.Rotation();
        return (flags, Compose(turn, move, r.Float()));
    }

    private static Matrix4x4 Compose(Matrix4x4 rotation, Vector3 move, float scale)
    {
        var m = rotation * Matrix4x4.CreateScale(scale);
        m.Translation = move;
        return m;
    }

    private static Shape? ReadShape(NifFile nif, int block, int number, Matrix4x4 world, Dictionary<int, int> nodeOf)
    {
        var data = nif.Blocks[block];
        string type = nif.TypeOf(block);
        var geometry = new Geometry();
        int skin, shader, alpha;
        if (NifLayout.BsTriShapeTypes.Contains(type))
        {
            (skin, shader, alpha) = NifLayout.ReadBsTriShapeRefs(data);
            var (layout, triangles, vertices, size) = NifLayout.ReadBsTriShapeGeometry(data);
            var r = new Reader(data, NifLayout.AvObjectEnd(data) + 16 + 12 + 16);
            geometry.Reset(vertices);
            if (size > 0)
            {
                ReadVertices(ref r, layout, vertices, geometry);
                for (int i = 0; i < triangles * 3; i++) geometry.Triangles.Add(r.UShort());
            }
            if (type == NifLayout.DynamicTriShapeType)
            {
                if (r.UInt() is var particles and > 0) r.Skip((int)particles);
                int count = (int)r.UInt() / 16;
                if (geometry.Positions.Length != count) geometry.Reset(count);
                for (int i = 0; i < count; i++)
                {
                    geometry.Positions[i] = r.Vector3();
                    r.Skip(4);
                }
                geometry.Moved = true;
            }
        }
        else
        {
            (int shapeData, skin, shader, alpha) = NifLayout.ReadNiGeometryRefs(data);
            if (Block(nif, shapeData, "NiTriShapeData") is not { } old) return null;  // strips are not used for clothes
            ReadOldData(old, geometry);
        }

        // Shapes with nothing to paint them are there for physics: the game does not draw them.
        if (ReadMaterial(nif, shader, alpha) is not { } material) return null;
        var binding = ReadSkin(nif, skin, geometry, nodeOf);
        if (geometry.Positions.Length == 0 || geometry.Triangles.Count == 0) return null;
        if (geometry.Triangles.Exists(t => t >= geometry.Positions.Length)) throw new InvalidDataException($"a triangle of {nif.NameOf(block)} has a vertex that does not exist");
        return new Shape
        {
            Name = nif.NameOf(block), Index = number, ToRoot = world, Skin = binding, Material = material,
            Positions = geometry.Positions, Normals = geometry.HasNormals ? geometry.Normals : [], Uvs = geometry.Uvs, Colors = geometry.HasColors ? geometry.Colors : [],
            Triangles = [.. geometry.Triangles], Parts = [.. geometry.Parts],
        };
    }

    internal sealed class Geometry
    {
        public Vector3[] Positions = [], Normals = [];
        public Vector2[] Uvs = [];
        public uint[] Colors = [];
        public ushort[] Bones = [];
        public float[] Weights = [];
        public readonly List<int> Triangles = [];
        public readonly List<ushort> Parts = [];
        public bool HasNormals, HasColors, HasSkin, Moved;

        public void Reset(int count)
        {
            Positions = new Vector3[count];
            Normals = new Vector3[count];
            Uvs = new Vector2[count];
            Colors = new uint[count];
            Bones = new ushort[count * 4];
            Weights = new float[count * 4];
        }
    }

    /// <summary>SE vertices: what each holds, and where, is told by a 64-bit description.</summary>
    private static void ReadVertices(ref Reader r, ulong layout, int count, Geometry to)
    {
        int size = (int)(layout & 0xF) * 4;
        int uvAt = At(8), normalAt = At(16), colorAt = At(24), skinAt = At(28);
        uint has = (uint)(layout >> 44);
        to.HasNormals = (has & 8) != 0;
        to.HasColors = (has & 0x20) != 0;
        to.HasSkin = (has & 0x40) != 0;
        for (int i = 0; i < count; i++)
        {
            var v = r.Take(size);
            if ((has & 1) != 0 && !to.Moved) to.Positions[i] = new(Single(v, 0), Single(v, 4), Single(v, 8));
            if ((has & 2) != 0) to.Uvs[i] = new(Half(v, uvAt), Half(v, uvAt + 2));
            if (to.HasNormals) to.Normals[i] = new(Byte(v[normalAt]), Byte(v[normalAt + 1]), Byte(v[normalAt + 2]));
            if (to.HasColors) to.Colors[i] = BinaryPrimitives.ReadUInt32LittleEndian(v[colorAt..]);
            if (!to.HasSkin) continue;
            for (int b = 0; b < 4; b++)
            {
                to.Weights[i * 4 + b] = Half(v, skinAt + b * 2);
                to.Bones[i * 4 + b] = v[skinAt + 8 + b];
            }
        }

        int At(int shift) => (int)(layout >> shift & 0xF) * 4;
        static float Byte(byte b) => b / 255f * 2 - 1;
        static float Single(ReadOnlySpan<byte> v, int at) => BinaryPrimitives.ReadSingleLittleEndian(v[at..]);
        static float Half(ReadOnlySpan<byte> v, int at) => (float)BinaryPrimitives.ReadHalfLittleEndian(v[at..]);
    }

    private static void ReadOldData(byte[] block, Geometry to)
    {
        var r = new Reader(block, 4);
        int count = r.UShort();
        to.Reset(count);
        r.Skip(2);  // keep and compress flags
        if (r.Byte() != 0) for (int i = 0; i < count; i++) to.Positions[i] = r.Vector3();
        int flags = r.UShort();
        r.Skip(4);  // material
        to.HasNormals = r.Byte() != 0;
        if (to.HasNormals)
        {
            for (int i = 0; i < count; i++) to.Normals[i] = r.Vector3();
            if ((flags & 0x1000) != 0) r.Skip(count * 24);
        }
        r.Skip(16);  // bounding sphere
        to.HasColors = r.Byte() != 0;
        if (to.HasColors)
        {
            for (int i = 0; i < count; i++)
            {
                uint color = 0;
                for (int c = 0; c < 4; c++) color |= (uint)Math.Clamp(r.Float() * 255 + 0.5f, 0, 255) << c * 8;
                to.Colors[i] = color;
            }
        }
        if ((flags & 1) != 0) for (int i = 0; i < count; i++) to.Uvs[i] = new(r.Float(), r.Float());
        r.Skip(6);  // consistency flags, additional data
        int triangles = r.UShort();
        r.Skip(4);
        if (r.Byte() == 0) return;
        for (int i = 0; i < triangles * 3; i++) to.Triangles.Add(r.UShort());
    }

    private static Skin? ReadSkin(NifFile nif, int instance, Geometry geometry, Dictionary<int, int> nodeOf)
    {
        if (instance < 0 || instance >= nif.BlockCount || !NifLayout.IsSkinInstance(nif.TypeOf(instance))) return null;
        var r = new Reader(nif.Blocks[instance], 0);
        int data = r.Int(), partition = r.Int();
        r.Skip(4);
        var bones = new int[r.Count(4)];
        for (int i = 0; i < bones.Length; i++) bones[i] = nodeOf.GetValueOrDefault(r.Int(), -1);
        ushort[] slots = [];
        if (nif.TypeOf(instance) == NifLayout.DismemberSkinInstanceType)
        {
            slots = new ushort[r.Count(4)];
            for (int i = 0; i < slots.Length; i++)
            {
                r.Skip(2);
                slots[i] = r.UShort();
            }
        }
        if (Block(nif, partition, NifLayout.SkinPartitionType) is { } parts) ReadPartitions(parts, nif.IsLegacy, slots, geometry);
        if (Block(nif, data, "NiSkinData") is not { } skin) return null;

        r = new Reader(skin, 52);  // the skin's own placement, which the game does not use to draw
        int count = Math.Min(r.Count(70), bones.Length);
        bool weighted = r.Byte() != 0;
        var toBone = new Matrix4x4[bones.Length];
        Array.Fill(toBone, Matrix4x4.Identity);
        var filled = geometry.HasSkin ? null : new byte[geometry.Positions.Length];
        for (int b = 0; b < count; b++)
        {
            var turn = r.Rotation();
            var move = r.Vector3();
            toBone[b] = Compose(turn, move, r.Float());
            r.Skip(16);
            int listed = r.UShort();
            if (!weighted) continue;
            for (int i = 0; i < listed; i++)
            {
                int vertex = r.UShort();
                float weight = r.Float();
                if (filled is null || vertex >= filled.Length) continue;
                int at = filled[vertex] < 4 ? filled[vertex]++ : Weakest(geometry.Weights, vertex, weight);
                if (at < 0) continue;
                geometry.Bones[vertex * 4 + at] = (ushort)b;
                geometry.Weights[vertex * 4 + at] = weight;
            }
        }
        for (int i = 0; i < geometry.Bones.Length; i++)
            if (geometry.Bones[i] >= bones.Length) geometry.Weights[i] = geometry.Bones[i] = 0;
        return new(bones, toBone, geometry.Bones, geometry.Weights);

        static int Weakest(float[] weights, int vertex, float than)
        {
            int least = 0;
            for (int i = 1; i < 4; i++) if (weights[vertex * 4 + i] < weights[vertex * 4 + least]) least = i;
            return weights[vertex * 4 + least] < than ? least : -1;
        }
    }

    /// <summary>The parts a skinned shape is drawn by; SE files keep the shape's vertices here too.</summary>
    internal static void ReadPartitions(byte[] block, bool legacy, ushort[] slots, Geometry geometry)
    {
        var r = new Reader(block, 0);
        int count = r.Int();
        if (!legacy)
        {
            uint size = r.UInt();
            int each = r.Int();
            ulong layout = r.ULong();
            if (size > 0 && each > 0)
            {
                int vertices = (int)(size / (uint)each);
                if (geometry.Positions.Length != vertices)
                {
                    if (geometry.Moved) throw new InvalidDataException("the moving shape and its skin have different vertices");
                    geometry.Reset(vertices);
                }
                ReadVertices(ref r, layout, vertices, geometry);
            }
        }
        geometry.Triangles.Clear();
        for (int p = 0; p < count; p++)
        {
            int vertices = r.UShort(), triangles = r.UShort(), bones = r.UShort(), strips = r.UShort(), weights = r.UShort();
            r.Skip(bones * 2);
            int[]? map = null;
            if (r.Byte() != 0)
            {
                map = new int[vertices];
                for (int i = 0; i < vertices; i++) map[i] = r.UShort();
            }
            if (r.Byte() != 0) r.Skip(vertices * weights * 4);
            var lengths = new int[strips];
            for (int i = 0; i < strips; i++) lengths[i] = r.UShort();
            int before = geometry.Triangles.Count;
            if (r.Byte() != 0)
            {
                if (strips == 0) for (int i = 0; i < triangles * 3; i++) Add(r.UShort());
                else
                {
                    foreach (int length in lengths)
                    {
                        var strip = new int[length];
                        for (int i = 0; i < length; i++) strip[i] = r.UShort();
                        for (int i = 2; i < length; i++)
                        {
                            var (a, b, c) = (i & 1) == 0 ? (strip[i - 2], strip[i - 1], strip[i]) : (strip[i - 1], strip[i - 2], strip[i]);
                            if (a == b || b == c || a == c) continue;
                            Add(a);
                            Add(b);
                            Add(c);
                        }
                    }
                }
            }
            if (r.Byte() != 0) r.Skip(vertices * weights);
            r.Skip(2);  // level of detail, shared buffer
            if (!legacy) r.Skip(8 + triangles * 6);  // vertex description, the triangles again
            if (p < slots.Length) for (int i = before; i < geometry.Triangles.Count; i += 3) geometry.Parts.Add(slots[p]);

            // LE numbers the vertices of each partition; SE uses the numbers of the whole shape.
            void Add(int vertex) => geometry.Triangles.Add(!legacy || map is null ? vertex : vertex < map.Length ? map[vertex] : int.MaxValue);
        }
        if (geometry.Parts.Count != geometry.Triangles.Count / 3) geometry.Parts.Clear();
    }

    private static Material? ReadMaterial(NifFile nif, int shader, int alpha)
    {
        var material = new Material();
        if (Block(nif, shader, "BSLightingShaderProperty") is { } lighting)
        {
            var r = new Reader(lighting, 0);
            uint kind = r.UInt();
            r.Skip(4);
            r.Skip(r.Count(4) * 4 + 4);
            uint flags1 = r.UInt(), flags2 = r.UInt();
            Vector2 offset = r.Vector2(), scale = r.Vector2();
            int set = r.Int();
            var emissive = r.Vector3();
            emissive *= r.Float();
            r.Skip(4);
            float opacity = r.Float();
            r.Skip(4);
            float gloss = r.Float();
            var specular = r.Vector3();
            float strength = r.Float();
            r.Skip(8);
            material = material with
            {
                ShaderType = kind, Flags1 = flags1, Flags2 = flags2, UvOffset = offset, UvScale = scale, Emissive = emissive, Alpha = opacity, Glossiness = gloss, Specular = specular, SpecularStrength = strength,
                EnvironmentScale = kind is Material.EnvironmentMap or Material.Eye && r.Left >= 4 ? r.Float() : 0,
                Tint = kind is Material.SkinTint or Material.HairTint && r.Left >= 12 ? r.Vector3() : null,
            };
            if (Block(nif, set, "BSShaderTextureSet") is { } textures)
            {
                var t = new Reader(textures, 0);
                int count = Math.Min(t.Count(4), material.Textures.Length);
                for (int i = 0; i < count; i++) material.Textures[i] = t.Text();
            }
        }
        else if (Block(nif, shader, "BSEffectShaderProperty") is { } effect)
        {
            var r = new Reader(effect, 4);
            r.Skip(r.Count(4) * 4 + 4);
            uint flags1 = r.UInt(), flags2 = r.UInt();
            Vector2 offset = r.Vector2(), scale = r.Vector2();
            string source = r.Text();
            r.Skip(4 + 16);
            var color = r.Vector3();
            float opacity = r.Float();
            material = material with { IsEffect = true, Flags1 = flags1, Flags2 = flags2, UvOffset = offset, UvScale = scale, Emissive = color * r.Float(), Alpha = opacity };
            material.Textures[0] = source;
        }
        else return null;
        if (Block(nif, alpha, "NiAlphaProperty") is { } property)
        {
            var r = new Reader(property, 4);
            r.Skip(r.Count(4) * 4 + 4);
            int flags = r.UShort();
            byte threshold = r.Byte();
            // Bits 1-4 say how what is drawn counts, 5-8 what is behind: 0 = as it is.
            material = material with { Blend = (flags & 1) != 0, Additive = (flags & 1) != 0 && (flags >> 5 & 15) == 0, Cutout = (flags & 1 << 9) != 0 ? threshold : (byte)0 };
        }
        return material;
    }

    private static byte[]? Block(NifFile nif, int index, string type) => index >= 0 && index < nif.BlockCount && nif.TypeOf(index) == type ? nif.Blocks[index] : null;

    private ref struct Reader(ReadOnlySpan<byte> data, int at)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _at = at;

        public readonly int Left => _data.Length - _at;

        public ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Left) throw new InvalidDataException("a block of the mesh is shorter than it says");
            var part = _data.Slice(_at, count);
            _at += count;
            return part;
        }

        public void Skip(int count) => Take(count);
        public byte Byte() => Take(1)[0];
        public ushort UShort() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public uint UInt() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        public ulong ULong() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        public float Float() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        public Vector2 Vector2() => new(Float(), Float());
        public Vector3 Vector3() => new(Float(), Float(), Float());

        /// <summary>A number of things that take at least so many bytes each.</summary>
        public int Count(int each)
        {
            int count = Int();
            return count >= 0 && (long)count * each <= Left ? count : throw new InvalidDataException("a block of the mesh holds an impossible number");
        }

        public string Text() => Encoding.Latin1.GetString(Take(Count(1))).TrimEnd('\0');

        /// <summary>Stored row by row for column vectors; turned around for row vectors.</summary>
        public Matrix4x4 Rotation()
        {
            var m = Matrix4x4.Identity;
            (m.M11, m.M21, m.M31) = (Float(), Float(), Float());
            (m.M12, m.M22, m.M32) = (Float(), Float(), Float());
            (m.M13, m.M23, m.M33) = (Float(), Float(), Float());
            return m;
        }
    }
}
