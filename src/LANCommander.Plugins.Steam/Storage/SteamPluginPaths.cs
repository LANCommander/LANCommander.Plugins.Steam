using LANCommander.SDK.Plugins;

namespace LANCommander.Plugins.Steam.Storage;

/// <summary>
/// Where the plugin keeps its own state.
/// </summary>
/// <remarks>
/// Everything lives in the <c>Data</c> folder inside the plugin's own folder, which the server keeps
/// when it installs an update over the plugin and deletes when the plugin is uninstalled.
/// </remarks>
public sealed class SteamPluginPaths(string root)
{
    /// <summary>Paths in the plugin's <c>Data</c> folder.</summary>
    public static SteamPluginPaths ForHost() => new(PluginPaths.GetDataDirectory<SteamPluginPaths>());

    public string Root { get; } = Path.GetFullPath(root);

    public string Settings => Path.Combine(Root, "settings.json");

    public string Profiles => Path.Combine(Root, "profiles.json");

    /// <summary>Which game each Steam app was imported as.</summary>
    public string Imports => Path.Combine(Root, "imports.json");

    /// <summary>The import queue and its history.</summary>
    public string Jobs => Path.Combine(Root, "jobs.json");

    /// <summary>Each account's library as last read, and the app info it was read with.</summary>
    public string Library => Path.Combine(Root, "Library");

    /// <summary>Where the plugin installs SteamCMD when asked to.</summary>
    public string SteamCmd => Path.Combine(Root, "SteamCMD");

    /// <summary>
    /// Where SteamCMD's homes on Linux are kept, one per account, holding its saved sign-ins; kept
    /// with the plugin's data so a replaced container still has them.
    /// </summary>
    public string SteamCmdHome => Path.Combine(Root, "SteamCMD", "home");

    /// <summary>Default scratch space for downloads and packages.</summary>
    public string DefaultWork => Path.Combine(Root, "Work");
}
