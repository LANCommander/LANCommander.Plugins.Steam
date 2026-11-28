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
    /// <summary>
    /// Where a game kept up to date by a package script is downloaded to; a directory for each
    /// branch, so following one never has to switch an install between them.
    /// </summary>
    string PackageDirectory(uint appId, string? branch = null);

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
        ILogger? output = null,
        string? branch = null,
        string? branchPassword = null);

    /// <summary>
    /// Downloads each depot at the manifest given into <paramref name="directory"/>, returning where
    /// the files are. The build is called <paramref name="version"/>, since Steam does not say.
    /// </summary>
    /// <exception cref="SteamAppDownloadException">SteamCMD failed.</exception>
    Task<SteamContent> DownloadManifestsAsync(
        uint appId,
        string? username,
        IReadOnlyDictionary<uint, ulong> manifests,
        string version,
        string directory,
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

    public string PackageDirectory(uint appId, string? branch = null)
    {
        var id = appId.ToString(CultureInfo.InvariantCulture);

        if (!string.IsNullOrWhiteSpace(branch) && !string.Equals(branch, SteamBranch.Public, StringComparison.OrdinalIgnoreCase))
        {
            if (!SteamAppDownloader.IsValidBranch(branch))
                throw new ArgumentException("Invalid branch", nameof(branch));

            id = $"{id}-{branch}";
        }

        return Path.Combine(settings.WorkDirectory, "Packages", id);
    }

    public async Task<SteamContent> UpdateAsync(
        uint appId,
        string? username,
        string directory,
        bool validate,
        IProgress<SteamAppDownloadProgress>? progress,
        CancellationToken cancellationToken,
        ILogger? output = null,
        string? branch = null,
        string? branchPassword = null)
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

        log.LogInformation("Downloading Steam app {AppId} ({Branch}) as {Username} into {Directory}", appId, branch ?? SteamBranch.Public, username ?? "anonymous", content);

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
                cancellationToken,
                branch,
                branchPassword);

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

    public async Task<SteamContent> DownloadManifestsAsync(
        uint appId,
        string? username,
        IReadOnlyDictionary<uint, ulong> manifests,
        string version,
        string directory,
        IProgress<SteamAppDownloadProgress>? progress,
        CancellationToken cancellationToken,
        ILogger? output = null)
    {
        var log = output ?? logger;
        var content = Path.Combine(directory, ContentDirectoryName);

        // Files from another build would be mixed in with these
        if (Directory.Exists(content))
            Directory.Delete(content, recursive: true);

        var path = steamCmd.Find()
                   ?? throw new SteamAppDownloadException("SteamCMD could not be found. Install it, or set its path, under Steam on the Accounts tab.");

        log.LogInformation(
            "Downloading Steam app {AppId} at manifests {Manifests} as {Username} into {Directory}",
            appId,
            string.Join(", ", manifests.Select(manifest => $"{manifest.Key}:{manifest.Value}")),
            username ?? "anonymous",
            content);

        await SteamDepotDownloader.DownloadAsync(
            path,
            appId,
            manifests.Select(manifest => new SteamDepotManifest(manifest.Key, manifest.Value)).ToList(),
            content,
            username,
            progress,
            log,
            cancellationToken);

        return new SteamContent(content, version);
    }
}
