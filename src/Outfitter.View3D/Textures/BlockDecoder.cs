using System.Buffers.Binary;

namespace Outfitter.View3D.Textures;

/// <summary>The 4x4 block formats of DirectX: BC1 to BC5 and BC7. Pixels come out as 0xAABBGGRR.</summary>
internal static class BlockDecoder
{
    private static uint Rgb565(int c)
    {
        int r = c >> 11 & 31, g = c >> 5 & 63, b = c & 31;
        return (uint)((r << 3 | r >> 2) | (g << 2 | g >> 4) << 8 | (b << 3 | b >> 2) << 16);
    }

    private static uint Mix(uint a, uint b, int wa, int wb, int over)
    {
        uint r = ((a & 0xFF) * (uint)wa + (b & 0xFF) * (uint)wb) / (uint)over;
        uint g = ((a >> 8 & 0xFF) * (uint)wa + (b >> 8 & 0xFF) * (uint)wb) / (uint)over;
        uint l = ((a >> 16 & 0xFF) * (uint)wa + (b >> 16 & 0xFF) * (uint)wb) / (uint)over;
        return r | g << 8 | l << 16;
    }

    /// <param name="cutout">BC1 may leave pixels out; in BC2 and BC3 the same bits mean four colors.</param>
    public static void Color(ReadOnlySpan<byte> block, Span<uint> to, bool cutout)
    {
        int c0 = BinaryPrimitives.ReadUInt16LittleEndian(block), c1 = BinaryPrimitives.ReadUInt16LittleEndian(block[2..]);
        uint bits = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
        Span<uint> colors = stackalloc uint[4];
        uint a = Rgb565(c0), b = Rgb565(c1);
        colors[0] = a | 0xFF000000;
        colors[1] = b | 0xFF000000;
        if (c0 > c1 || !cutout)
        {
            colors[2] = Mix(a, b, 2, 1, 3) | 0xFF000000;
            colors[3] = Mix(a, b, 1, 2, 3) | 0xFF000000;
        }
        else
        {
            colors[2] = Mix(a, b, 1, 1, 2) | 0xFF000000;
            colors[3] = 0;
        }
        for (int i = 0; i < 16; i++, bits >>= 2) to[i] = colors[(int)(bits & 3)];
    }

    public static void Alpha4(ReadOnlySpan<byte> block, Span<uint> to)
    {
        ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(block);
        for (int i = 0; i < 16; i++, bits >>= 4) to[i] = to[i] & 0xFFFFFF | (uint)(bits & 15) * 17 << 24;
    }

    /// <summary>A channel of its own: the alpha of BC3, or a channel of BC4 and BC5.</summary>
    public static void Channel(ReadOnlySpan<byte> block, Span<uint> to, int shift, bool signed)
    {
        int a = signed ? Math.Max((sbyte)block[0], (sbyte)-127) + 127 : block[0], b = signed ? Math.Max((sbyte)block[1], (sbyte)-127) + 127 : block[1];
        int top = signed ? 254 : 255;
        Span<uint> values = stackalloc uint[8];
        values[0] = (uint)a;
        values[1] = (uint)b;
        if (a > b)
        {
            for (int i = 1; i < 7; i++) values[i + 1] = (uint)((a * (7 - i) + b * i) / 7);
        }
        else
        {
            for (int i = 1; i < 5; i++) values[i + 1] = (uint)((a * (5 - i) + b * i) / 5);
            values[6] = 0;
            values[7] = (uint)top;
        }
        ulong bits = BinaryPrimitives.ReadUInt64LittleEndian(block) >> 16;
        uint keep = ~(0xFFu << shift);
        for (int i = 0; i < 16; i++, bits >>= 3) to[i] = to[i] & keep | values[(int)(bits & 7)] << shift;
    }

    private readonly record struct Mode(int Subsets, int PartitionBits, int RotationBits, int SelectorBits, int ColorBits, int AlphaBits, bool OwnP, bool SharedP, int IndexBits, int Index2Bits);

    private static readonly Mode[] Modes =
    [
        new(3, 4, 0, 0, 4, 0, true, false, 3, 0), new(2, 6, 0, 0, 6, 0, false, true, 3, 0), new(3, 6, 0, 0, 5, 0, false, false, 2, 0), new(2, 6, 0, 0, 7, 0, true, false, 2, 0),
        new(1, 0, 2, 1, 5, 6, false, false, 2, 3), new(1, 0, 2, 0, 7, 8, false, false, 2, 2), new(1, 0, 0, 0, 7, 7, true, false, 4, 0), new(2, 6, 0, 0, 5, 5, true, false, 2, 0),
    ];

    private static readonly int[][] Weights = [[], [], [0, 21, 43, 64], [0, 9, 18, 27, 37, 46, 55, 64], [0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64]];

    private static readonly string[] Two =
    [
        "0011001100110011", "0001000100010001", "0111011101110111", "0001001100110111", "0000000100010011", "0011011101111111", "0001001101111111", "0000000100110111",
        "0000000000010011", "0011011111111111", "0000000101111111", "0000000000010111", "0001011111111111", "0000000011111111", "0000111111111111", "0000000000001111",
        "0000100011101111", "0111000100000000", "0000000010001110", "0111001100010000", "0011000100000000", "0000100011001110", "0000000010001100", "0111001100110001",
        "0011000100010000", "0000100010001100", "0110011001100110", "0011011001101100", "0001011111101000", "0000111111110000", "0111000110001110", "0011100110011100",
        "0101010101010101", "0000111100001111", "0101101001011010", "0011001111001100", "0011110000111100", "0101010110101010", "0110100101101001", "0101101010100101",
        "0111001111001110", "0001001111001000", "0011001001001100", "0011101111011100", "0110100110010110", "0011110011000011", "0110011010011001", "0000011001100000",
        "0100111001000000", "0010011100100000", "0000001001110010", "0000010011100100", "0110110010010011", "0011011011001001", "0110001110011100", "0011100111000110",
        "0110110011001001", "0110001100111001", "0111111010000001", "0001100011100111", "0000111100110011", "0011001111110000", "0010001011101110", "0100010001110111",
    ];

    private static readonly string[] Three =
    [
        "0011001102212222", "0001001122112221", "0000200122112211", "0222002200110111", "0000000011221122", "0011001100220022", "0022002211111111", "0011001122112211",
        "0000000011112222", "0000111111112222", "0000111122222222", "0012001200120012", "0112011201120112", "0122012201220122", "0011011211221222", "0011200122002220",
        "0001001101121122", "0111001120012200", "0000112211221122", "0022002200221111", "0111011102220222", "0001000122212221", "0000001101220122", "0000110022102210",
        "0122012200110000", "0012001211222222", "0110122112210110", "0000011012211221", "0022110211020022", "0110011020022222", "0011012201220011", "0000200022112221",
        "0000000211221222", "0222002200120011", "0011001200220222", "0120012001200120", "0000111122220000", "0120120120120120", "0120201212010120", "0011220011220011",
        "0011112222000011", "0101010122222222", "0000000021212121", "0022112200221122", "0022001100220011", "0220122102201221", "0101222222220101", "0000212121212121",
        "0101010101012222", "0222011102220111", "0002111200021112", "0000211221122112", "0222011101110222", "0002111211120002", "0110011001102222", "0000000021122112",
        "0110011022222222", "0022001100110022", "0022112211220022", "0000000000002112", "0002000100020001", "0222122202221222", "0101222222222222", "0111201122012220",
    ];

    // The pixel of each subset whose index is one bit short.
    private static readonly byte[] TwoAnchor =
    [
        15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
        15, 15, 6, 8, 2, 8, 15, 15, 2, 8, 2, 2, 2, 15, 15, 6, 6, 2, 6, 8, 15, 15, 2, 2, 15, 15, 15, 15, 15, 2, 2, 15,
    ];

    private static readonly byte[] ThreeAnchor1 =
    [
        3, 3, 15, 15, 8, 3, 15, 15, 8, 8, 6, 6, 6, 5, 3, 3, 3, 3, 8, 15, 3, 3, 6, 10, 5, 8, 8, 6, 8, 5, 15, 15,
        8, 15, 3, 5, 6, 10, 8, 15, 15, 3, 15, 5, 15, 15, 15, 15, 3, 15, 5, 5, 5, 8, 5, 10, 5, 10, 8, 13, 15, 12, 3, 3,
    ];

    private static readonly byte[] ThreeAnchor2 =
    [
        15, 8, 8, 3, 15, 15, 3, 8, 15, 15, 15, 15, 15, 15, 15, 8, 15, 8, 15, 3, 15, 8, 15, 8, 3, 15, 6, 10, 15, 15, 10, 8,
        15, 3, 15, 10, 10, 8, 9, 10, 6, 15, 8, 15, 3, 6, 6, 8, 15, 3, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 3, 15, 15, 8,
    ];

    private static readonly byte[] TwoSets = [.. Two.SelectMany(p => p.Select(c => (byte)(c - '0')))], ThreeSets = [.. Three.SelectMany(p => p.Select(c => (byte)(c - '0')))];

    private ref struct Bits(ReadOnlySpan<byte> block)
    {
        private UInt128 _left = BinaryPrimitives.ReadUInt128LittleEndian(block);

        public int Take(int count)
        {
            int value = (int)(uint)_left & ((1 << count) - 1);
            _left >>= count;
            return value;
        }
    }

    public static void Bc7(ReadOnlySpan<byte> block, Span<uint> to)
    {
        int number = System.Numerics.BitOperations.TrailingZeroCount(block[0]);
        if (number > 7)
        {
            to[..16].Clear();
            return;
        }
        var mode = Modes[number];
        var bits = new Bits(block);
        bits.Take(number + 1);
        int partition = bits.Take(mode.PartitionBits), rotation = bits.Take(mode.RotationBits), selector = bits.Take(mode.SelectorBits);

        int ends = mode.Subsets * 2;
        Span<int> e = stackalloc int[6 * 4];
        for (int channel = 0; channel < 3; channel++)
            for (int i = 0; i < ends; i++) e[i * 4 + channel] = bits.Take(mode.ColorBits);
        for (int i = 0; i < ends; i++) e[i * 4 + 3] = mode.AlphaBits > 0 ? bits.Take(mode.AlphaBits) : 255;

        int colorBits = mode.ColorBits, alphaBits = mode.AlphaBits;
        if (mode.OwnP || mode.SharedP)
        {
            Span<int> p = stackalloc int[6];
            if (mode.OwnP) for (int i = 0; i < ends; i++) p[i] = bits.Take(1);
            else for (int i = 0; i < mode.Subsets; i++) p[i * 2] = p[i * 2 + 1] = bits.Take(1);
            colorBits++;
            if (alphaBits > 0) alphaBits++;
            for (int i = 0; i < ends; i++)
                for (int channel = 0; channel < (alphaBits > 0 ? 4 : 3); channel++) e[i * 4 + channel] = e[i * 4 + channel] << 1 | p[i];
        }
        for (int i = 0; i < ends; i++)
        {
            for (int channel = 0; channel < 3; channel++) e[i * 4 + channel] = Widen(e[i * 4 + channel], colorBits);
            if (alphaBits > 0) e[i * 4 + 3] = Widen(e[i * 4 + 3], alphaBits);
        }

        var sets = mode.Subsets == 1 ? default : (mode.Subsets == 2 ? TwoSets : ThreeSets).AsSpan(partition * 16, 16);
        int anchor1 = mode.Subsets == 1 ? -1 : mode.Subsets == 2 ? TwoAnchor[partition] : ThreeAnchor1[partition];
        int anchor2 = mode.Subsets == 3 ? ThreeAnchor2[partition] : -1;
        Span<int> first = stackalloc int[16], second = stackalloc int[16];
        for (int i = 0; i < 16; i++) first[i] = bits.Take(i == 0 || i == anchor1 || i == anchor2 ? mode.IndexBits - 1 : mode.IndexBits);
        if (mode.Index2Bits > 0) for (int i = 0; i < 16; i++) second[i] = bits.Take(i == 0 ? mode.Index2Bits - 1 : mode.Index2Bits);

        var firstWeights = Weights[mode.IndexBits];
        var secondWeights = Weights[mode.Index2Bits];
        for (int i = 0; i < 16; i++)
        {
            int at = (mode.Subsets == 1 ? 0 : sets[i]) * 8;
            int colorWeight = firstWeights[first[i]], alphaWeight = colorWeight;
            if (mode.Index2Bits > 0)
            {
                alphaWeight = secondWeights[second[i]];
                if (selector == 1) (colorWeight, alphaWeight) = (alphaWeight, colorWeight);
            }
            int r = Between(e[at], e[at + 4], colorWeight), g = Between(e[at + 1], e[at + 5], colorWeight), b = Between(e[at + 2], e[at + 6], colorWeight), a = Between(e[at + 3], e[at + 7], alphaWeight);
            if (rotation == 1) (a, r) = (r, a);
            else if (rotation == 2) (a, g) = (g, a);
            else if (rotation == 3) (a, b) = (b, a);
            to[i] = (uint)(r | g << 8 | b << 16 | a << 24);
        }

        static int Widen(int value, int bits)
        {
            value <<= 8 - bits;
            return value | value >> bits;
        }

        static int Between(int a, int b, int weight) => (a * (64 - weight) + b * weight + 32) >> 6;
    }
}
