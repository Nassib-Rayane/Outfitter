using System.Text;
using Stt.Vfs;

namespace Outfitter.Core.World;

/// <summary>The player's level in the latest save, to start from the level the user plays at.</summary>
public static class SaveGames
{
    public static int? LatestPlayerLevel(Mo2Profile profile)
    {
        try
        {
            var folder = new DirectoryInfo(profile.SavesFolder);
            var latest = folder.Exists ? folder.EnumerateFiles("*.ess").MaxBy(f => f.LastWriteTimeUtc) : null;
            return latest is null ? null : ReadLevel(latest.FullName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Header: magic, header size, version, save number, player name, then the level.</summary>
    public static int? ReadLevel(string path)
    {
        using var reader = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        if (Encoding.ASCII.GetString(reader.ReadBytes(13)) != "TESV_SAVEGAME") return null;
        reader.ReadBytes(12);
        reader.ReadBytes(reader.ReadUInt16());
        int level = reader.ReadInt32();
        return level is > 0 and < 1000 ? level : null;
    }
}
