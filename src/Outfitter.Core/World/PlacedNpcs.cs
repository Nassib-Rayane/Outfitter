using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mutagen.Bethesda.Plugins;
using Stt.Vfs;

namespace Outfitter.Core.World;

/// <summary>
/// How many times each NPC record is placed in the world. Read straight from the plugin files:
/// only cells are walked and everything but placed NPCs is stepped over, which is far quicker
/// than opening each cell as a record.
/// </summary>
public sealed class PlacedNpcs
{
    private const uint Deleted = 0x20, Compressed = 0x40000;

    private readonly Dictionary<FormKey, int> _counts = [];

    /// <summary>Nobody placed anywhere, for tests.</summary>
    internal static readonly PlacedNpcs None = new();

    /// <summary>Placed references in all.</summary>
    public int Total { get; private init; }

    public int Of(FormKey npc) => _counts.GetValueOrDefault(npc);

    public static PlacedNpcs Read(GameLoadOrder loadOrder)
    {
        var plugins = loadOrder.Plugins;
        var parts = new List<(FormKey Reference, FormKey Base)>[plugins.Count];
        Parallel.For(0, plugins.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 2, 2, 12) }, i =>
        {
            var found = new List<(FormKey, FormKey)>();
            try { new Walker(plugins[i], found).Walk(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }  // the records' reader reports it
            parts[i] = found;
        });

        // The last plugin to touch a reference decides; a null base marks a deleted one.
        var references = new Dictionary<FormKey, FormKey>();
        foreach (var part in parts)
        {
            foreach (var (reference, npc) in part) references[reference] = npc;
        }
        var result = new PlacedNpcs { Total = references.Count(r => !r.Value.IsNull) };
        foreach (var npc in references.Values)
        {
            if (!npc.IsNull) result._counts[npc] = result._counts.GetValueOrDefault(npc) + 1;
        }
        return result;
    }

    private sealed class Walker(ActivePlugin plugin, List<(FormKey, FormKey)> found)
    {
        private readonly ModKey[] _masters = [.. (plugin.Header?.Masters ?? []).Select(m => ModKey.FromFileName(m)), ModKey.FromFileName(plugin.Name)];
        private readonly byte[] _header = new byte[24];
        private FileStream _stream = null!;

        public void Walk()
        {
            using var stream = _stream = new FileStream(plugin.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
            long end = stream.Length;
            Record(out _, out uint headerSize, out _, out _);
            stream.Seek(headerSize, SeekOrigin.Current);
            while (stream.Position + 24 <= end)
            {
                long start = stream.Position;
                string type = Record(out _, out uint size, out _, out uint label);
                if (type != "GRUP") throw new InvalidDataException($"Expected a group at {start:X}.");
                if (Encoding.ASCII.GetString(BitConverter.GetBytes(label)) is "CELL" or "WRLD") Group(start + size);
                stream.Position = start + size;
            }
        }

        private void Group(long end)
        {
            while (_stream.Position + 24 <= end)
            {
                long start = _stream.Position;
                string type = Record(out uint flags, out uint size, out uint id, out _);
                if (type == "GRUP")
                {
                    Group(start + size);
                    _stream.Position = start + size;
                    continue;
                }
                if (type == "ACHR") Npc(flags, size, id);
                _stream.Position = start + 24 + size;
            }
        }

        private void Npc(uint flags, uint size, uint id)
        {
            var reference = Key(id);
            if ((flags & Deleted) != 0)
            {
                found.Add((reference, FormKey.Null));
                return;
            }
            var buffer = ArrayPool<byte>.Shared.Rent((int)size);
            try
            {
                _stream.ReadExactly(buffer, 0, (int)size);
                ReadOnlySpan<byte> data = buffer.AsSpan(0, (int)size);
                if ((flags & Compressed) != 0)
                {
                    var plain = new byte[BinaryPrimitives.ReadUInt32LittleEndian(data)];
                    using var zlib = new ZLibStream(new MemoryStream(buffer, 4, (int)size - 4), CompressionMode.Decompress);
                    zlib.ReadExactly(plain);
                    data = plain;
                }
                for (int p = 0; p + 6 <= data.Length;)
                {
                    int length = BinaryPrimitives.ReadUInt16LittleEndian(data[(p + 4)..]);
                    if (data.Slice(p, 4).SequenceEqual("NAME"u8) && length >= 4)
                    {
                        found.Add((reference, Key(BinaryPrimitives.ReadUInt32LittleEndian(data[(p + 6)..]))));
                        return;
                    }
                    p += 6 + length;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }

        private FormKey Key(uint id) => new(_masters[Math.Min((int)(id >> 24), _masters.Length - 1)], id & 0xFFFFFF);

        /// <summary>For a group, <paramref name="id"/> is its type and <paramref name="label"/> what it holds.</summary>
        private string Record(out uint flags, out uint size, out uint id, out uint label)
        {
            _stream.ReadExactly(_header, 0, 24);
            size = BinaryPrimitives.ReadUInt32LittleEndian(_header.AsSpan(4));
            flags = label = BinaryPrimitives.ReadUInt32LittleEndian(_header.AsSpan(8));
            id = BinaryPrimitives.ReadUInt32LittleEndian(_header.AsSpan(12));
            return Encoding.ASCII.GetString(_header, 0, 4);
        }
    }
}
