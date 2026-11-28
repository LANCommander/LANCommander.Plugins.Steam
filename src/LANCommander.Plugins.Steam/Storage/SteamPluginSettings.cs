namespace LANCommander.Plugins.Steam.Storage;

/// <summary>Settings an administrator can change from the plugin's pages.</summary>
public sealed record SteamPluginSettings
{
    /// <summary>
    /// Path to the SteamCMD executable. Empty means SteamCMD is looked for in the usual places, and
    /// the one found is saved here.
    /// </summary>
    public string? SteamCmdPath { get; init; }

    /// <summary>
    /// Scratch space SteamCMD downloads games into and packages are built in. Empty means the
    /// default.
    /// </summary>
    public string? WorkDirectory { get; init; }

    /// <summary>How many imports run at once. Takes effect when the server restarts.</summary>
    public int MaxConcurrentImports { get; init; } = 1;

    /// <summary>Archive storage location offered first when queueing an import.</summary>
    public Guid? DefaultStorageLocationId { get; init; }

    /// <summary>Ids of the server's redistributables every imported game is linked to.</summary>
    public IReadOnlyList<Guid> Redistributables { get; init; } = [];

    /// <summary>Whether the library offers to give imported games a package script by default.</summary>
    public bool IncludePackageScript { get; init; } = true;

    /// <summary>Leave each import's downloaded files in the work directory afterwards, for troubleshooting.</summary>
    public bool KeepWorkFiles { get; init; }
}
