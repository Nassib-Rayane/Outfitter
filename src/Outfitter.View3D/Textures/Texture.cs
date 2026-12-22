namespace Outfitter.View3D.Textures;

/// <summary>A picture and its smaller versions, as 0xAABBGGRR pixels.</summary>
public sealed class Texture
{
    public readonly record struct Level(int Width, int Height, uint[] Pixels);

    public Level[] Levels { get; }
    public int Width => Levels[0].Width;
    public int Height => Levels[0].Height;

    /// <param name="levels">From the largest down; the missing ones are made.</param>
    public Texture(IEnumerable<Level> levels)
    {
        var all = levels.ToList();
        while (all[^1] is { } last && (last.Width > 1 || last.Height > 1)) all.Add(Half(last));
        Levels = [.. all];
    }

    private static Level Half(Level from)
    {
        int width = Math.Max(1, from.Width / 2), height = Math.Max(1, from.Height / 2);
        int right = from.Width > 1 ? 1 : 0, down = from.Height > 1 ? from.Width : 0;
        var to = new uint[width * height];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int at = (from.Height > 1 ? y * 2 : 0) * from.Width + (from.Width > 1 ? x * 2 : 0);
                uint a = from.Pixels[at], b = from.Pixels[at + right], c = from.Pixels[at + down], d = from.Pixels[at + right + down];
                uint even = ((a & 0xFF00FF) + (b & 0xFF00FF) + (c & 0xFF00FF) + (d & 0xFF00FF) + 0x20002) >> 2;
                uint odd = ((a >> 8 & 0xFF00FF) + (b >> 8 & 0xFF00FF) + (c >> 8 & 0xFF00FF) + (d >> 8 & 0xFF00FF) + 0x20002) >> 2;
                to[y * width + x] = (even & 0xFF00FF) | (odd & 0xFF00FF) << 8;
            }
        }
        return new(width, height, to);
    }
}
