using System.Buffers.Binary;
using System.Numerics;

namespace Outfitter.View3D.Textures;

/// <summary>Reads the DDS files the game uses, from the first level no larger than asked.</summary>
public static class DdsReader
{
    private enum Kind { Bc1, Bc2, Bc3, Bc4, Bc4Signed, Bc5, Bc5Signed, Bc7, Masks }

    private readonly record struct Format(Kind Kind, int Bits, uint R = 0, uint G = 0, uint B = 0, uint A = 0);

    public static Texture Read(byte[] file, int largest) => Read(new MemoryStream(file, writable: false), largest);

    /// <summary>Only the levels wanted are read: the full picture is often sixteen times what is shown.</summary>
    public static Texture Read(Stream stream, int largest)
    {
        var file = new byte[Math.Min(148, stream.Length)];
        stream.ReadExactly(file);
        if (file.Length < 128 || BinaryPrimitives.ReadUInt32LittleEndian(file) != 0x20534444) throw new InvalidDataException("not a DDS file");
        int height = Int(12), width = Int(16), levels = Math.Max(1, Int(28));
        if (width is <= 0 or > 32768 || height is <= 0 or > 32768) throw new InvalidDataException($"impossible size {width} x {height}");
        int start = 128;
        uint flags = (uint)Int(80);
        Format format;
        if ((flags & 4) != 0)
        {
            string code = System.Text.Encoding.ASCII.GetString(file, 84, 4);
            if (code == "DX10")
            {
                if (file.Length < 148) throw new InvalidDataException("the file is cut short");
                start = 148;
                format = FromDxgi(Int(128));
            }
            else
            {
                format = code switch
                {
                    "DXT1" => new(Kind.Bc1, 4), "DXT2" or "DXT3" => new(Kind.Bc2, 8), "DXT4" or "DXT5" => new(Kind.Bc3, 8),
                    "ATI1" or "BC4U" => new(Kind.Bc4, 4), "BC4S" => new(Kind.Bc4Signed, 4), "ATI2" or "BC5U" => new(Kind.Bc5, 8), "BC5S" => new(Kind.Bc5Signed, 8),
                    _ => throw new NotSupportedException($"DDS format {code} is not supported"),
                };
            }
        }
        else
        {
            int bits = Int(88);
            if (bits is not (8 or 16 or 24 or 32)) throw new NotSupportedException($"DDS with {bits} bits per pixel is not supported");
            uint red = (uint)Int(92), green = (uint)Int(96), blue = (uint)Int(100), alpha = (flags & 3) != 0 ? (uint)Int(104) : 0;
            // Luminance files give their only mask as red.
            if (green == 0 && blue == 0 && (flags & 0x40) == 0) green = blue = red;
            format = new(Kind.Masks, bits, red, green, blue, alpha);
        }

        var result = new List<Texture.Level>();
        for (int level = 0; level < levels; level++, width = Math.Max(1, width / 2), height = Math.Max(1, height / 2))
        {
            long size = format.Kind == Kind.Masks ? ((long)width * format.Bits + 7) / 8 * height : (long)((width + 3) / 4) * ((height + 3) / 4) * format.Bits * 2;
            if (start + size > stream.Length)
            {
                if (result.Count > 0) break;
                throw new InvalidDataException("the file is cut short");
            }
            bool last = level == levels - 1 || start + size >= stream.Length;
            if (last || Math.Max(width, height) <= largest)
            {
                var data = new byte[size];
                stream.Position = start;
                stream.ReadExactly(data);
                result.Add(new(width, height, Decode(data, width, height, format)));
            }
            start += (int)size;
        }
        // Without smaller versions in the file, the full picture was read: bring it down to size.
        var texture = new Texture(result);
        int from = Array.FindIndex(texture.Levels, l => Math.Max(l.Width, l.Height) <= largest);
        return from <= 0 ? texture : new Texture(texture.Levels[from..]);

        int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
    }

    private static Format FromDxgi(int number) => number switch
    {
        70 or 71 or 72 => new(Kind.Bc1, 4),
        73 or 74 or 75 => new(Kind.Bc2, 8),
        76 or 77 or 78 => new(Kind.Bc3, 8),
        79 or 80 => new(Kind.Bc4, 4),
        81 => new(Kind.Bc4Signed, 4),
        82 or 83 => new(Kind.Bc5, 8),
        84 => new(Kind.Bc5Signed, 8),
        97 or 98 or 99 => new(Kind.Bc7, 8),
        27 or 28 or 29 => new(Kind.Masks, 32, 0xFF, 0xFF00, 0xFF0000, 0xFF000000),
        87 or 90 or 91 => new(Kind.Masks, 32, 0xFF0000, 0xFF00, 0xFF, 0xFF000000),
        88 or 92 or 93 => new(Kind.Masks, 32, 0xFF0000, 0xFF00, 0xFF),
        49 => new(Kind.Masks, 16, 0xFF, 0xFF00),
        61 => new(Kind.Masks, 8, 0xFF, 0xFF, 0xFF),
        65 => new(Kind.Masks, 8, 0, 0, 0, 0xFF),
        85 => new(Kind.Masks, 16, 0xF800, 0x7E0, 0x1F),
        86 => new(Kind.Masks, 16, 0x7C00, 0x3E0, 0x1F, 0x8000),
        115 => new(Kind.Masks, 16, 0xF00, 0xF0, 0xF, 0xF000),
        _ => throw new NotSupportedException($"DDS format {number} is not supported"),
    };

    private static uint[] Decode(ReadOnlyMemory<byte> data, int width, int height, Format format)
    {
        var pixels = new uint[width * height];
        if (format.Kind == Kind.Masks)
        {
            Masks(data.Span, pixels, width, height, format);
            return pixels;
        }
        int across = (width + 3) / 4, down = (height + 3) / 4, blockSize = format.Bits * 2;
        void Row(int row)
        {
            var from = data.Span;
            Span<uint> block = stackalloc uint[16];
            for (int column = 0; column < across; column++)
            {
                var bytes = from.Slice((row * across + column) * blockSize, blockSize);
                switch (format.Kind)
                {
                    case Kind.Bc1: BlockDecoder.Color(bytes, block, cutout: true); break;
                    case Kind.Bc2: BlockDecoder.Color(bytes[8..], block, cutout: false); BlockDecoder.Alpha4(bytes, block); break;
                    case Kind.Bc3: BlockDecoder.Color(bytes[8..], block, cutout: false); BlockDecoder.Channel(bytes, block, 24, false); break;
                    case Kind.Bc7: BlockDecoder.Bc7(bytes, block); break;
                    case Kind.Bc4 or Kind.Bc4Signed:
                        block.Fill(0xFF000000);
                        BlockDecoder.Channel(bytes, block, 0, format.Kind == Kind.Bc4Signed);
                        for (int i = 0; i < 16; i++) block[i] |= (block[i] & 0xFF) << 8 | (block[i] & 0xFF) << 16;
                        break;
                    default:
                        block.Fill(0xFF000000);
                        BlockDecoder.Channel(bytes, block, 0, format.Kind == Kind.Bc5Signed);
                        BlockDecoder.Channel(bytes[8..], block, 8, format.Kind == Kind.Bc5Signed);
                        break;
                }
                for (int y = 0; y < 4 && row * 4 + y < height; y++)
                    block.Slice(y * 4, Math.Min(4, width - column * 4)).CopyTo(pixels.AsSpan((row * 4 + y) * width + column * 4));
            }
        }
        if (down >= 32) Parallel.For(0, down, Row);
        else for (int row = 0; row < down; row++) Row(row);
        return pixels;
    }

    private static void Masks(ReadOnlySpan<byte> data, uint[] pixels, int width, int height, Format format)
    {
        int bytes = format.Bits / 8;
        for (int i = 0; i < width * height; i++)
        {
            uint value = 0;
            for (int b = 0; b < bytes; b++) value |= (uint)data[i * bytes + b] << b * 8;
            pixels[i] = Channel(value, format.R) | Channel(value, format.G) << 8 | Channel(value, format.B) << 16 | (format.A == 0 ? 255 : Channel(value, format.A)) << 24;
        }

        static uint Channel(uint value, uint mask)
        {
            if (mask == 0) return 0;
            int shift = BitOperations.TrailingZeroCount(mask);
            uint top = mask >> shift;
            return top == 255 ? value >> shift & 255 : (uint)((ulong)(value >> shift & top) * 255 / top);
        }
    }
}
