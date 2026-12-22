using System.Security.Cryptography;
using System.Text;

namespace Outfitter.Core;

/// <summary>Where Outfitter keeps its own files: "work" beside the sources, or beside the program when it runs elsewhere.</summary>
public static class WorkFolder
{
    public static string Path { get; } = Find();

    /// <summary>What to undo in one MO2 instance, known by its mods folder.</summary>
    public static string HistoryOf(string modsFolder)
    {
        string full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(modsFolder)).ToUpperInvariant();
        return System.IO.Path.Combine(Path, "history", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..12]);
    }

    private static string Find()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (File.Exists(System.IO.Path.Combine(folder.FullName, "Directory.Build.props"))) return System.IO.Path.Combine(folder.FullName, "work");
        return System.IO.Path.Combine(AppContext.BaseDirectory, "work");
    }
}
