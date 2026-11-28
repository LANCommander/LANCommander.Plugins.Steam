using System.Globalization;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.Steam.Services;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Steam.Packaging;

/// <summary>A game's files as SteamCMD left them, ready to archive.</summary>
/// <param name="ContentDirectory">The game's files, and nothing else.</param>
/// <param name="BuildId">The Steam build they are.</param>
public sealed record SteamContent(string ContentDirectory, string BuildId);

/// <summary>Brings a game's files up to date from Steam.</summary>
public interface ISteamContentUpdater
{
    /// <summary>Where a game kept up to date by a package script is downloaded to.</summary>
    string PackageDirectory(uint appId);

    /// <summary>
    /// Downloads or updates a game in <paramref name="directory"/>, returning where its files are.
    /// </summary>
    /// <exception cref="SteamAppDownloadException">SteamCMD failed.</exception>
    Task<SteamContent> UpdateAsync(
        uint appId,
        string? username,
        string directory,
        bool validate,
        IProgress<SteamAppDownloadProgress>? progress,
        CancellationToken cancellationToken,
        ILogger? output = null);
}

/// <summary>
/// Downloads a game with SteamCMD into a directory that holds only the game's files, so the
/// directory can be archived as it is.
/// </summary>
/// <remarks>
/// <para>
/// SteamCMD records an install in a <c>steamapps</c> folder inside the install directory. That is
/// moved out to a sibling <c>state</c> folder after each download and back in before the next, so
/// the archive does not carry it and the next download is still an update rather than a fresh one.
/// </para>
/// <para>
/// A game kept for its package script lives in <c>Packages/{AppId}</c> under the work directory,
/// so that each run of the script only downloads what changed.
/// </para>
/// </remarks>
public sealed class SteamContentUpdater(
    SteamSettingsStore settings,
    SteamCmdLocator steamCmd,
    ILogger<SteamContentUpdater> logger) : ISteamContentUpdater
{
    private const string ContentDirectoryName = "content";
    private const string StateDirectoryName = "state";

    public string PackageDirectory(uint appId)
        => Path.Combine(settings.WorkDirectory, "Packages", appId.ToString(CultureInfo.InvariantCulture));

    public async Task<SteamContent> UpdateAsync(
        uint appId,
        string? username,
        string directory,
        bool validate,
        IProgress<SteamAppDownloadProgress>? progress,
        CancellationToken cancellationToken,
        ILogger? output = null)
    {
        var log = output ?? logger;

        var content = Path.Combine(directory, ContentDirectoryName);
        var state = Path.Combine(directory, StateDirectoryName);
        var inside = Path.Combine(content, SteamAppDownloader.StateDirectoryName);

        Directory.CreateDirectory(content);

        // Put SteamCMD's record of the install back, unless it is there already
        if (Directory.Exists(state) && !Directory.Exists(inside))
            Directory.Move(state, inside);

        var path = steamCmd.Find()
                   ?? throw new SteamAppDownloadException("SteamCMD could not be found. Install it, or set its path, under Steam on the Accounts tab.");

        log.LogInformation("Downloading Steam app {AppId} as {Username} into {Directory}", appId, username ?? "anonymous", content);

        try
        {
            var result = await SteamAppDownloader.DownloadAsync(
                path,
                appId,
                content,
                username,
                platform: "windows",
                validate,
                progress,
                log,
                cancellationToken);

            return new SteamContent(content, result.BuildId);
        }
        finally
        {
            // Whether or not SteamCMD finished, its record goes back outside the content, where an
            // archive will not pick it up. A partial download is resumed from it next time.
            if (Directory.Exists(inside))
            {
                if (Directory.Exists(state))
                    Directory.Delete(state, recursive: true);

                Directory.Move(inside, state);
            }
        }
    }
}
