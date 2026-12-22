namespace Stt.Nif;

/// <summary>
/// Offset arithmetic shared by everything that reads block bodies. Block contents stay opaque
/// byte arrays in <see cref="NifFile"/>, so each reader needs the same handful of layouts, and
/// having two copies of fragile offset maths is how silent corruption starts.
/// </summary>
/// <remarks>
/// Adapted from NPCNViewer, where the AvObject prefix and skin reference were measured over 2827
/// shapes in 400 FaceGeom files, in both LE (BsVersion 83) and SE (100). The other layouts follow
/// NifTools' nif.xml for BsVersion 83/100 and are checked against real files by the test suite.
/// </remarks>
public static class NifLayout
{
    public static readonly IReadOnlySet<string> NodeTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "NiNode", "BSFadeNode", "BSLeafAnimNode", "BSOrderedNode", "BSValueNode", "NiBillboardNode",
        "BSMultiBoundNode", "BSTreeNode", "NiSwitchNode", "NiLODNode", "BSDamageStage", "BSBlastNode",
        "BSDebrisNode", "BSMasterParticleSystem", "BSFaceGenNiNode", "BSRangeNode", "NiSortAdjustNode",
    };

    /// <summary>Shapes whose skin reference follows a bounding sphere (Skyrim SE geometry).</summary>
    public static readonly IReadOnlySet<string> BsTriShapeTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "BSTriShape", "BSDynamicTriShape", "BSSubIndexTriShape", "BSMeshLODTriShape",
    };

    /// <summary>Older NiGeometry shapes (Skyrim LE layout), which keep their data in a separate block.</summary>
    public static readonly IReadOnlySet<string> NiGeometryTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "NiTriShape", "NiTriStrips", "BSLODTriShape", "BSSegmentedTriShape",
    };

    public const string DynamicTriShapeType = "BSDynamicTriShape";
    public const string SkinPartitionType = "NiSkinPartition";
    public const string DismemberSkinInstanceType = "BSDismemberSkinInstance";

    public static bool IsShape(string type) => BsTriShapeTypes.Contains(type) || NiGeometryTypes.Contains(type);

    public static bool IsSkinInstance(string type) => type is "NiSkinInstance" or DismemberSkinInstanceType;

    /// <summary>
    /// Offset of the first field after NiObjectNET + NiAVObject, common to nodes and shapes:
    /// name(4) numExtra(4) extras(4n) controller(4) flags(4) translation(12) rotation(36)
    /// scale(4) collisionObject(4).
    /// </summary>
    public static int AvObjectEnd(byte[] block)
    {
        int p = 4;
        int numExtra = ReadInt(block, p); p += 4;
        if (numExtra < 0 || numExtra > (block.Length / 4) + 1)
            throw new InvalidDataException("Implausible extra-data count in NIF block.");
        p += 4 * numExtra;
        p += 4;                    // controller
        p += 4 + 12 + 36 + 4;      // flags, translation, rotation, scale
        p += 4;                    // collision object
        return p;
    }

    /// <summary>Extra-data references of an NiObjectNET block whose name starts at <paramref name="nameOffset"/>.</summary>
    public static int[] ReadExtraData(byte[] block, int nameOffset = 0)
    {
        int count = ReadInt(block, nameOffset + 4);
        if (count < 0 || count > block.Length / 4) throw new InvalidDataException("Implausible extra-data count in NIF block.");
        var refs = new int[count];
        for (int i = 0; i < count; i++) refs[i] = ReadInt(block, nameOffset + 8 + i * 4);
        return refs;
    }

    /// <summary>Controller reference of an NiObjectNET block whose name starts at <paramref name="nameOffset"/>.</summary>
    public static int ReadController(byte[] block, int nameOffset = 0)
    {
        int count = ReadInt(block, nameOffset + 4);
        return ReadInt(block, nameOffset + 8 + count * 4);
    }

    /// <summary>Collision-object reference, the last field of NiAVObject.</summary>
    public static int ReadCollisionObject(byte[] block) => ReadInt(block, AvObjectEnd(block) - 4);

    /// <summary>Block index of a shape's skin instance, or -1 when it has none.</summary>
    public static int ReadSkinRef(byte[] block, bool isBsTriShape)
    {
        int p = AvObjectEnd(block);
        // BSTriShape stores a bounding sphere before its skin reference; the older NiTriShape
        // stores its geometry-data reference there instead.
        p += isBsTriShape ? 16 : 4;
        return ReadInt(block, p);
    }

    /// <summary>skin, shader and alpha references of a BSTriShape-family shape.</summary>
    public static (int Skin, int Shader, int Alpha) ReadBsTriShapeRefs(byte[] block)
    {
        int p = AvObjectEnd(block) + 16; // bounding sphere
        return (ReadInt(block, p), ReadInt(block, p + 4), ReadInt(block, p + 8));
    }

    /// <summary>
    /// Vertex description, triangle and vertex counts and inline data size of an SE BSTriShape-family
    /// shape (after its skin, shader and alpha references). Skinned shapes normally keep their
    /// geometry in the skin partition and store a data size of 0.
    /// </summary>
    public static (ulong VertexDesc, int Triangles, int Vertices, uint DataSize) ReadBsTriShapeGeometry(byte[] block)
    {
        int p = AvObjectEnd(block) + 16 + 12;
        if (p + 16 > block.Length) throw new InvalidDataException("Shape block ends before its geometry header.");
        return (BitConverter.ToUInt64(block, p), ReadUShort(block, p + 8), ReadUShort(block, p + 10), BitConverter.ToUInt32(block, p + 12));
    }

    /// <summary>data, skin, shader and alpha references of an NiGeometry shape (LE layout).</summary>
    public static (int Data, int Skin, int Shader, int Alpha) ReadNiGeometryRefs(byte[] block)
    {
        int p = AvObjectEnd(block);
        int data = ReadInt(block, p);
        int skin = ReadInt(block, p + 4);
        p += 8;

        // Material data: count, names (string refs), extra data (ints), active material, dirty flag.
        int numMaterials = ReadInt(block, p);
        if (numMaterials < 0 || numMaterials > block.Length / 8) throw new InvalidDataException("Implausible material count in NIF shape.");
        p += 4 + numMaterials * 8 + 4 + 1;

        return (data, skin, ReadInt(block, p), ReadInt(block, p + 4));
    }

    /// <summary>
    /// Texture-set reference of a BSLightingShaderProperty. Skyrim writes the shader type before
    /// the NiObjectNET name, so the name sits at offset 4.
    /// </summary>
    public static int ReadLightingShaderTextureSet(byte[] block)
    {
        int numExtra = ReadInt(block, 8);
        if (numExtra < 0 || numExtra > block.Length / 4) throw new InvalidDataException("Implausible extra-data count in shader property.");
        // shaderType(4) name(4) numExtra(4) extras(4n) controller(4) flags1(4) flags2(4) uvOffset(8) uvScale(8)
        return ReadInt(block, 12 + numExtra * 4 + 4 + 4 + 4 + 8 + 8);
    }

    /// <summary>Child block indices of a NiNode-derived block.</summary>
    public static int[] ReadChildren(byte[] block)
    {
        int p = AvObjectEnd(block);
        int count = ReadInt(block, p); p += 4;
        if (count < 0 || count > block.Length / 4) throw new InvalidDataException("Implausible child count in NIF node.");

        var children = new int[count];
        for (int i = 0; i < count; i++) children[i] = ReadInt(block, p + i * 4);
        return children;
    }

    /// <summary>Dynamic-effect (light) references that follow a node's children.</summary>
    public static int[] ReadEffects(byte[] block)
    {
        int p = AvObjectEnd(block);
        int children = ReadInt(block, p);
        p += 4 + children * 4;
        if (p + 4 > block.Length) return [];

        int count = ReadInt(block, p); p += 4;
        if (count < 0 || count > block.Length / 4) throw new InvalidDataException("Implausible effect count in NIF node.");

        var effects = new int[count];
        for (int i = 0; i < count; i++) effects[i] = ReadInt(block, p + i * 4);
        return effects;
    }

    public static float ReadFloat(byte[] block, int offset)
    {
        if (offset < 0 || offset + 4 > block.Length)
            throw new InvalidDataException("NIF block is shorter than its declared layout.");
        return BitConverter.ToSingle(block, offset);
    }

    public static int ReadInt(byte[] block, int offset)
    {
        if (offset < 0 || offset + 4 > block.Length)
            throw new InvalidDataException("NIF block is shorter than its declared layout.");
        return BitConverter.ToInt32(block, offset);
    }

    public static ushort ReadUShort(byte[] block, int offset)
    {
        if (offset < 0 || offset + 2 > block.Length)
            throw new InvalidDataException("NIF block is shorter than its declared layout.");
        return BitConverter.ToUInt16(block, offset);
    }
}
