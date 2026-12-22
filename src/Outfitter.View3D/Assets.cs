using Outfitter.Core;
using Outfitter.View3D.Meshes;
using Outfitter.View3D.Textures;
using Stt.Vfs;

namespace Outfitter.View3D;

/// <summary>Meshes and textures as the game finds them: loose files first, then archives. Keeps the last ones read.</summary>
public sealed class Assets
{
    private const long MeshMemory = 150_000_000, TextureMemory = 350_000_000;

    private readonly Setup _setup;
    private readonly Lazy<bool> _archives;
    private readonly Recent<(Mesh? Mesh, string? Error)> _meshes = new(MeshMemory);
    private readonly Recent<(Texture? Texture, string? Error)> _textures = new(TextureMemory);

    public Assets(Setup setup)
    {
        _setup = setup;
        // Listing the archives takes a second or two, and most armors are loose files.
        _archives = new(() =>
        {
            if (ReferenceEquals(setup.Vfs.Archives, ArchiveSet.Empty)) ArchiveSet.Build(setup.Vfs, setup.LoadOrder, GameIni.Load(setup.Profile.IniFolder));
            return true;
        });
    }

    public static string MeshPath(string path) => DataPath.InFolder(path, "meshes", out _);
    public static string TexturePath(string path) => DataPath.InFolder(path, "textures", out _);

    public VfsFile? Find(string path)
    {
        if (_setup.Vfs.TryGetLoose(path, out var loose)) return loose;
        _ = _archives.Value;
        return _setup.Vfs.Resolve(path);
    }

    /// <summary>A mesh, or why there is none.</summary>
    public (Mesh? Mesh, string? Error) Mesh(string path) => _meshes.Get(path, () => Load(path, file => MeshReader.Read(_setup.Vfs.ReadAllBytes(file))), m => m.Mesh?.Shapes.Sum(s => 60L * s.Positions.Length + 12L * s.Triangles.Length) ?? 0);

    /// <param name="largest">Larger versions of the texture are left out.</param>
    public (Texture? Texture, string? Error) Texture(string path, int largest) =>
        _textures.Get($"{largest}|{path}", () => Load(path, file => ReadTexture(file, largest)), t => t.Texture is { } texture ? texture.Width * (long)texture.Height * 16 / 3 : 0);

    private Texture ReadTexture(VfsFile file, int largest)
    {
        if (!file.IsLoose) return DdsReader.Read(_setup.Vfs.ReadAllBytes(file), largest);
        using var stream = new FileStream(file.FullPath!, FileMode.Open, FileAccess.Read, FileShare.Read, 1);
        return DdsReader.Read(stream, largest);
    }

    private (T?, string?) Load<T>(string path, Func<VfsFile, T> read) where T : class
    {
        if (Find(path) is not { } file) return (null, "not found");
        try
        {
            return (read(file), null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, ex.Message);
        }
    }

    /// <summary>What was asked for last, up to an amount of memory.</summary>
    private sealed class Recent<T>(long most)
    {
        private sealed record Entry(Lazy<T> Value)
        {
            public long Used, Size;
        }

        private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
        private long _clock, _held;

        public T Get(string key, Func<T> load, Func<T, long> size)
        {
            Entry entry;
            lock (_entries)
            {
                if (!_entries.TryGetValue(key, out entry!)) _entries[key] = entry = new(new Lazy<T>(load));
                entry.Used = ++_clock;
            }
            var value = entry.Value.Value;
            lock (_entries)
            {
                if (entry.Size == 0 && _entries.ContainsKey(key)) _held += entry.Size = Math.Max(1, size(value));
                while (_held > most && _entries.Count > 1)
                {
                    var oldest = _entries.Where(e => e.Value.Size > 0 && e.Value != entry).MinBy(e => e.Value.Used);
                    if (oldest.Value is null) break;
                    _held -= oldest.Value.Size;
                    _entries.Remove(oldest.Key);
                }
            }
            return value;
        }
    }
}
