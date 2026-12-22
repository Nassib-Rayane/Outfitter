using System.Text.Json;
using Stt.Vfs;

namespace Outfitter.Core;

/// <summary>What Outfitter remembers between runs.</summary>
/// <param name="Mo2Folder">The folder of the MO2 instance, or null before it is known.</param>
public sealed record Settings(string? Mo2Folder = null, string? Profile = null, int? PlayerLevel = null)
{
    private static string FilePath => Path.Combine(WorkFolder.Path, "settings.json");

    public static Settings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or JsonException)
        {
            return new();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(WorkFolder.Path);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>The MO2 folder in use, else the only one that can be meant; null when the user has to say.</summary>
    public string? FindMo2()
    {
        if (Mo2Folder is not null) return Mo2Folder;
        if (Mo2Instance.Discover(AppContext.BaseDirectory) is { } around) return around;
        // Instances that are not portable are kept here, one folder each.
        string shared = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModOrganizer");
        var instances = Directory.Exists(shared) ? Directory.GetDirectories(shared).Where(IsSkyrim).ToList() : [];
        return instances is [var only] ? only : null;
    }

    /// <summary>Whether a folder holds an MO2 instance for Skyrim Special Edition.</summary>
    public static bool IsSkyrim(string folder)
    {
        try
        {
            return File.Exists(Mo2Instance.Load(folder).GameExecutablePath);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
