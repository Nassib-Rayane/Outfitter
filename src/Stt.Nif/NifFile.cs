using System.Text;

namespace Stt.Nif;

/// <summary>Why a NIF could not be read.</summary>
public enum NifErrorKind
{
    /// <summary>Not a Gamebryo/NetImmerse file at all.</summary>
    NotNif,

    /// <summary>A valid NIF, but for another game (Oblivion, Fallout 3/4...).</summary>
    WrongGame,

    /// <summary>A Skyrim NIF from before the release format (user version 12, BS version below 83).</summary>
    PreReleaseSkyrim,

    /// <summary>The file stops before the structure it declares is complete.</summary>
    Truncated,

    /// <summary>The header is readable but contradicts itself or the file size.</summary>
    Inconsistent,

    /// <summary>
    /// The block-size table disagrees with the body, but the file ends with a complete footer:
    /// the blocks are most likely intact and only the table is wrong (a tool edited a block
    /// without updating its size).
    /// </summary>
    SizeTable,
}

public sealed class NifFormatException(NifErrorKind kind, string message) : Exception(message)
{
    public NifErrorKind Kind { get; } = kind;
}

/// <summary>
/// Exact reader for the NIF files Skyrim uses (version 20.2.0.7, user version 12, little-endian).
/// Only the header is interpreted; block bodies stay opaque byte arrays for the inspectors.
/// </summary>
/// <remarks>
/// Adapted from NPCNViewer's reader, whose field order was measured against 400 real FaceGeom files
/// covering both Skyrim LE (BsVersion 83) and SE (100). Three details are easy to get wrong:
///   - the header string is terminated by '\n', not by a NUL byte;
///   - the block-type table precedes the string table;
///   - NumStrings precedes MaxStringLength.
/// For scanning, every count is checked against the file size before anything is allocated, so a
/// garbage file is reported as corrupt instead of exhausting memory.
/// </remarks>
public sealed class NifFile
{
    // 20.2.0.7 packed as one byte per component.
    public const uint SkyrimVersion = 0x14020007;
    public const uint SkyrimUserVersion = 12;
    public const uint BsVersionLegacy = 83;
    public const uint BsVersionSpecialEdition = 100;

    public string HeaderString { get; private set; } = "";
    public uint Version { get; private set; }
    public uint UserVersion { get; private set; }
    public uint BsVersion { get; private set; }

    public List<string> BlockTypes { get; } = [];
    public List<ushort> BlockTypeIndex { get; } = [];
    public List<byte[]> Blocks { get; } = [];
    public List<string> Strings { get; } = [];
    public List<uint> Groups { get; } = [];
    public List<int> Roots { get; } = [];

    public int BlockCount => Blocks.Count;

    /// <summary>Skyrim LE layout (BsVersion 83), which SE loads with caveats.</summary>
    public bool IsLegacy => BsVersion == BsVersionLegacy;

    public string TypeOf(int blockIndex) => BlockTypes[BlockTypeIndex[blockIndex]];

    public string NameOf(int blockIndex) => StringAt(blockIndex, 0);

    /// <summary>
    /// Resolves the string-table reference stored at <paramref name="offset"/> inside a block,
    /// or an empty string when the offset is out of range or the reference is null.
    /// </summary>
    public string StringAt(int blockIndex, int offset)
    {
        var block = Blocks[blockIndex];
        if (offset < 0 || offset + 4 > block.Length) return string.Empty;
        int stringIndex = BitConverter.ToInt32(block, offset);
        return stringIndex >= 0 && stringIndex < Strings.Count ? Strings[stringIndex] : string.Empty;
    }

    /// <summary>Reads the header only far enough to tell which game wrote the file.</summary>
    /// <returns>False when the data is not a NIF at all.</returns>
    public static bool TryReadVersion(ReadOnlySpan<byte> data, out uint version, out uint userVersion, out uint bsVersion)
    {
        version = userVersion = bsVersion = 0;
        int newline = data[..Math.Min(data.Length, 128)].IndexOf((byte)'\n');
        if (newline < 0 || !LooksLikeNifHeader(data[..newline])) return false;

        int p = newline + 1;
        if (data.Length < p + 4) return false;
        version = BitConverter.ToUInt32(data[p..]);
        p += 4;
        if (version != SkyrimVersion) return true;

        // endian(1) userVersion(4) numBlocks(4) bsVersion(4)
        if (data.Length < p + 13) return true;
        userVersion = BitConverter.ToUInt32(data[(p + 1)..]);
        bsVersion = BitConverter.ToUInt32(data[(p + 9)..]);
        return true;
    }

    public static NifFile Read(byte[] data)
    {
        try
        {
            return ReadCore(data);
        }
        catch (EndOfStreamException)
        {
            // A file that stops mid-structure is a corrupt NIF, not a programming error.
            throw new NifFormatException(NifErrorKind.Truncated, "The file ends in the middle of its header.");
        }
    }

    private static NifFile ReadCore(byte[] data)
    {
        if (data.Length == 0)
            throw new NifFormatException(NifErrorKind.Truncated, "The file is empty.");

        int newline = Array.IndexOf(data, (byte)'\n', 0, Math.Min(data.Length, 128));
        if (newline < 0 || !LooksLikeNifHeader(data.AsSpan(0, newline)))
            throw new NifFormatException(NifErrorKind.NotNif, "Not a NIF file: the Gamebryo header string is missing.");

        var nif = new NifFile { HeaderString = Encoding.ASCII.GetString(data, 0, newline) };

        using var ms = new MemoryStream(data, writable: false);
        using var r = new BinaryReader(ms, Encoding.ASCII, leaveOpen: true);
        ms.Position = newline + 1;

        nif.Version = r.ReadUInt32();
        if (nif.Version != SkyrimVersion)
            throw new NifFormatException(NifErrorKind.WrongGame,
                $"NIF version {FormatVersion(nif.Version)} is not Skyrim's 20.2.0.7 (older Gamebryo game).");

        byte endian = r.ReadByte();
        if (endian != 1)
            throw new NifFormatException(NifErrorKind.WrongGame, "Big-endian NIF (console format).");

        nif.UserVersion = r.ReadUInt32();
        uint numBlocks = r.ReadUInt32();
        nif.BsVersion = r.ReadUInt32();

        if (nif.UserVersion == SkyrimUserVersion && nif.BsVersion is > 0 and < BsVersionLegacy)
            throw new NifFormatException(NifErrorKind.PreReleaseSkyrim,
                $"User version {nif.UserVersion} / BS version {nif.BsVersion} is a pre-release Skyrim format (expected 12 / 83 or 100).");
        if (nif.UserVersion != SkyrimUserVersion || (nif.BsVersion != BsVersionLegacy && nif.BsVersion != BsVersionSpecialEdition))
            throw new NifFormatException(NifErrorKind.WrongGame,
                $"User version {nif.UserVersion} / BS version {nif.BsVersion} is not Skyrim (expected 12 / 83 or 100){DescribeGame(nif.UserVersion, nif.BsVersion)}.");

        Require(numBlocks <= (ulong)data.Length / 6, $"Implausible block count {numBlocks} for a {data.Length}-byte file.");

        ReadShortString(r); // author
        ReadShortString(r); // process script
        ReadShortString(r); // export script

        ushort numTypes = r.ReadUInt16();
        for (int i = 0; i < numTypes; i++) nif.BlockTypes.Add(ReadSizedString(r, data.Length));

        for (int i = 0; i < numBlocks; i++)
        {
            ushort typeIndex = r.ReadUInt16();
            if (typeIndex >= numTypes)
                throw new NifFormatException(NifErrorKind.Inconsistent, $"Block {i} refers to out-of-range block type {typeIndex}.");
            nif.BlockTypeIndex.Add(typeIndex);
        }

        var sizes = new uint[numBlocks];
        long totalSize = 0;
        for (int i = 0; i < numBlocks; i++)
        {
            sizes[i] = r.ReadUInt32();
            totalSize += sizes[i];
        }

        uint numStrings = r.ReadUInt32();
        Require(numStrings <= (ulong)data.Length / 4, $"Implausible string count {numStrings}.");
        r.ReadUInt32(); // max string length
        for (int i = 0; i < numStrings; i++) nif.Strings.Add(ReadSizedString(r, data.Length));

        uint numGroups = r.ReadUInt32();
        Require(numGroups <= (ulong)data.Length / 4, $"Implausible group count {numGroups}.");
        for (int i = 0; i < numGroups; i++) nif.Groups.Add(r.ReadUInt32());

        long blocksStart = ms.Position;
        long remaining = data.Length - blocksStart;
        if (totalSize > remaining)
        {
            if (EndsWithFooter(data, numBlocks, out int footerLength))
                throw SizeTableError(totalSize, remaining - footerLength);
            throw new NifFormatException(NifErrorKind.Truncated,
                $"The block-size table needs {totalSize} bytes but only {remaining} remain: the file is truncated.");
        }

        for (int i = 0; i < numBlocks; i++)
            nif.Blocks.Add(r.ReadBytes((int)sizes[i]));

        uint numRoots = r.ReadUInt32();
        // Every mesh has a root; zero here means the footer was read from the wrong place.
        if (numRoots == 0 || numRoots > numBlocks)
        {
            if (EndsWithFooter(data, numBlocks, out int footerLength))
                throw SizeTableError(totalSize, remaining - footerLength);
            throw new NifFormatException(NifErrorKind.Inconsistent, $"Implausible root count {numRoots} for {numBlocks} blocks.");
        }
        for (int i = 0; i < numRoots; i++) nif.Roots.Add(r.ReadInt32());

        // Every byte should be accounted for. Bytes left over after a footer whose roots are valid
        // are harmless: real FaceGen files saved over a longer file without truncation end with
        // stale data, and the engine stops reading at the footer. A footer that does not make sense
        // means the block-size table disagrees with the body.
        if (ms.Position != data.Length)
        {
            bool footerValid = numRoots > 0 && nif.Roots.All(root => root >= 0 && root < numBlocks);
            if (!footerValid)
            {
                if (EndsWithFooter(data, numBlocks, out int footerLength))
                    throw SizeTableError(totalSize, remaining - footerLength);
                throw new NifFormatException(NifErrorKind.Inconsistent,
                    $"The header accounts for {ms.Position} bytes but the file is {data.Length}: the block-size table does not match the body.");
            }
            nif.TrailingBytes = data.Length - ms.Position;
        }

        return nif;
    }

    private static NifFormatException SizeTableError(long tableTotal, long blockBytes) =>
        new(NifErrorKind.SizeTable,
            $"The block-size table adds up to {tableTotal} bytes but the blocks take {blockBytes}: the table is wrong, "
            + "while the file ends with a complete footer (the blocks are probably intact).");

    /// <summary>
    /// True when the file ends with a plausible footer: a root count of 1 to 4 followed by that many
    /// valid block indices. A truncated file stops in the middle of a block instead.
    /// </summary>
    private static bool EndsWithFooter(byte[] data, uint numBlocks, out int footerLength)
    {
        for (int roots = 1; roots <= 4; roots++)
        {
            footerLength = 4 + 4 * roots;
            if (data.Length < footerLength) break;
            int start = data.Length - footerLength;
            if (BitConverter.ToUInt32(data, start) != roots) continue;
            bool valid = true;
            for (int i = 0; i < roots && valid; i++)
            {
                int root = BitConverter.ToInt32(data, start + 4 + 4 * i);
                valid = root >= 0 && root < numBlocks;
            }
            if (valid) return true;
        }
        footerLength = 0;
        return false;
    }

    /// <summary>Stale bytes after a valid footer; harmless, kept for diagnostics.</summary>
    public long TrailingBytes { get; private set; }

    public static string FormatVersion(uint v) => $"{v >> 24}.{(v >> 16) & 0xFF}.{(v >> 8) & 0xFF}.{v & 0xFF}";

    private static string DescribeGame(uint userVersion, uint bsVersion) => (userVersion, bsVersion) switch
    {
        (11, 34) => " — this is a Fallout 3 / New Vegas mesh",
        (12, 130) => " — this is a Fallout 4 mesh",
        (12, 155) => " — this is a Fallout 76 mesh",
        (12, 172) => " — this is a Starfield mesh",
        _ => "",
    };

    private static bool LooksLikeNifHeader(ReadOnlySpan<byte> header) =>
        header.StartsWith("Gamebryo File Format"u8) || header.StartsWith("NetImmerse File Format"u8);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new NifFormatException(NifErrorKind.Inconsistent, message);
    }

    // Short strings are a byte length followed by that many bytes, the trailing NUL included.
    private static void ReadShortString(BinaryReader r)
    {
        int length = r.ReadByte();
        if (r.ReadBytes(length).Length != length) throw new EndOfStreamException();
    }

    private static string ReadSizedString(BinaryReader r, long fileLength)
    {
        uint length = r.ReadUInt32();
        if (length > fileLength) throw new NifFormatException(NifErrorKind.Inconsistent, $"Implausible string length {length}.");
        var bytes = r.ReadBytes((int)length);
        if (bytes.Length != length) throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }
}
