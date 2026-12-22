namespace Stt.Core;

/// <summary>Folders the game, SKSE and this tool use outside the MO2 instance.</summary>
public static class KnownPaths
{
    /// <summary>
    /// The game's "My Games" folder. Bethesda suffixes it per store, so the edition MO2 records
    /// (Steam, GOG, Epic...) decides which one the game actually writes to.
    /// </summary>
    public static string MyGamesFolder(string? edition)
    {
        string documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        string e = edition?.ToLowerInvariant() ?? "";
        string folder = e switch
        {
            _ when e.Contains("gog") => "Skyrim Special Edition GOG",
            _ when e.Contains("epic") => "Skyrim Special Edition EPIC",
            _ when e.Contains("microsoft") || e.Contains("xbox") || e == "ms" => "Skyrim Special Edition MS",
            _ => "Skyrim Special Edition",
        };
        return Path.Combine(documents, "My Games", folder);
    }

    /// <summary>Where SKSE, its plugins and Crash Logger write their logs.</summary>
    public static string SkseLogFolder(string? edition) => Path.Combine(MyGamesFolder(edition), "SKSE");

    /// <summary>
    /// Shared folder between <c>stt</c> and the SKSE plugin. It sits outside the game's Data folder
    /// on purpose, so nothing the plugin writes ends up in MO2's overwrite.
    /// </summary>
    public static string ExchangeFolder(string? edition) => Path.Combine(SkseLogFolder(edition), "StabilityTester");

    /// <summary>Per-user cache and settings.</summary>
    public static string AppDataFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StabilityTester");
}
