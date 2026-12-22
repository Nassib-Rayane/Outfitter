using System.Text;

namespace Stt.Vfs;

/// <summary>
/// The TES4 header record of a plugin: flags, header version and masters. Read directly because
/// it is all the load-order checks need, and it is far cheaper than opening the whole plugin.
/// </summary>
/// <param name="Version">HEDR version: 0.94 for Skyrim LE plugins, 1.7 for SE, 1.71 for AE's extended light range.</param>
/// <param name="FormVersion">Form version of the TES4 record: 43 when last saved by the LE Creation Kit, 44 for SE.</param>
public sealed record PluginHeader(uint Flags, float Version, uint NumRecords, uint NextObjectId, IReadOnlyList<string> Masters, ushort FormVersion)
{
    public const uint MasterFlag = 0x1;
    public const uint LocalizedFlag = 0x80;
    public const uint LightFlag = 0x200;

    public bool HasMasterFlag => (Flags & MasterFlag) != 0;
    public bool HasLightFlag => (Flags & LightFlag) != 0;

    /// <summary>Header version 1.71 allows light plugins to use object IDs below 0x800 (game 1.6.1130+).</summary>
    public bool AllowsLowerLightRange => Version >= 1.705f;

    public static PluginHeader Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
        using var r = new BinaryReader(stream, Encoding.ASCII);

        if (stream.Length < 24) throw new InvalidDataException("The file is too small to be a plugin.");
        string type = Encoding.ASCII.GetString(r.ReadBytes(4));
        if (type != "TES4") throw new InvalidDataException($"The file does not start with a TES4 header (found '{type}').");

        uint dataSize = r.ReadUInt32();
        uint flags = r.ReadUInt32();
        r.ReadBytes(8); // form id, version control
        ushort formVersion = r.ReadUInt16();
        r.ReadUInt16(); // version control 2
        if (dataSize > stream.Length - 24) throw new InvalidDataException("The TES4 header runs past the end of the file.");

        var data = r.ReadBytes((int)dataSize);
        float version = 0;
        uint numRecords = 0, nextObjectId = 0;
        var masters = new List<string>();

        int p = 0;
        uint largeSize = 0;
        while (p + 6 <= data.Length)
        {
            string sub = Encoding.ASCII.GetString(data, p, 4);
            int size = BitConverter.ToUInt16(data, p + 4);
            p += 6;

            if (sub == "XXXX")
            {
                largeSize = BitConverter.ToUInt32(data, p);
                p += size;
                continue;
            }
            if (largeSize != 0)
            {
                size = (int)largeSize;
                largeSize = 0;
            }
            if (p + size > data.Length) throw new InvalidDataException($"Subrecord {sub} runs past the end of the header.");

            switch (sub)
            {
                case "HEDR" when size >= 12:
                    version = BitConverter.ToSingle(data, p);
                    numRecords = BitConverter.ToUInt32(data, p + 4);
                    nextObjectId = BitConverter.ToUInt32(data, p + 8);
                    break;
                case "MAST":
                    masters.Add(Encoding.UTF8.GetString(data, p, size).TrimEnd('\0'));
                    break;
            }
            p += size;
        }

        return new PluginHeader(flags, version, numRecords, nextObjectId, masters, formVersion);
    }
}
