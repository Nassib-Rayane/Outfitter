namespace Stt.Vfs;

/// <summary>Spelling rules for paths relative to the game's Data folder.</summary>
public static class DataPath
{
    /// <summary>
    /// Canonical spelling for lookups: backslashes, no leading separator or <c>data\</c> prefix,
    /// no doubled separators. Case is preserved; every index compares case-insensitively.
    /// </summary>
    public static string Normalize(string path)
    {
        var s = path.Trim().Trim('\0').Replace('/', '\\');
        while (s.Contains(@"\\", StringComparison.Ordinal)) s = s.Replace(@"\\", @"\", StringComparison.Ordinal);
        while (s.StartsWith(@".\", StringComparison.Ordinal)) s = s[2..];
        s = s.TrimStart('\\');
        if (s.StartsWith(@"data\", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        return s;
    }

    /// <summary>
    /// Resolves a path the way the engine resolves asset paths stored in meshes and records: it
    /// is relative to <paramref name="folder"/> (e.g. <c>textures</c>) when it does not already
    /// start with it, and an absolute path is cut back to that folder.
    /// </summary>
    public static string InFolder(string path, string folder, out bool wasAbsolute)
    {
        string s = Normalize(path);
        wasAbsolute = s.Length > 1 && (s[1] == ':' || path.StartsWith(@"\\", StringComparison.Ordinal));

        string marker = folder + @"\";
        if (wasAbsolute)
        {
            int at = s.IndexOf(@"\" + marker, StringComparison.OrdinalIgnoreCase);
            if (at >= 0) return s[(at + 1)..];
        }

        return s.StartsWith(marker, StringComparison.OrdinalIgnoreCase) ? s : marker + s;
    }

    public static bool HasExtension(string path, string extension) =>
        path.EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    public static bool IsUnder(string path, string folder) =>
        path.Length > folder.Length
        && path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
        && path[folder.Length] == '\\';
}
