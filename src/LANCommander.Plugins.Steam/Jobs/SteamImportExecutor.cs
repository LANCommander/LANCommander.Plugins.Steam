using System.Globalization;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.Packaging;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;
using LANCommander.Steam.Abstractions;
using LANCommander.Steam.Models.SteamCmdNet;
using LANCommander.Steam.Services;
using Microsoft.Extensions.Logging;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Plugins.Steam.Jobs;

/// <summary>Runs one import from start to finish.</summary>
public interface ISteamImportExecutor
{
    Task<SteamImportOutcome> ExecuteAsync(SteamImportJobSnapshot job, ISteamImportReporter reporter, CancellationToken cancellationToken);
}

/// <summary>
/// Downloads a game from Steam with SteamCMD, packages it with its store details, artwork and
/// optionally a package script, and imports it.
/// </summary>
/// <remarks>
/// <para>
/// A game given a package script is downloaded into the directory the script updates, so the
/// script's first run only downloads what changed since the import. Any other game is downloaded
/// into the import's own work directory, which is deleted afterwards. A failed import keeps its
/// download, so a retry resumes it.
/// </para>
/// <para>
/// A game imported before is updated with a new version rather than added again: the plugin
/// remembers which game each app became, and failing that, finds the game by its Steam id.
/// </para>
/// <para>
/// A branch is downloaded with SteamCMD's <c>app_update -beta</c>, and its package script follows
/// the branch. A build pinned by depot manifests is downloaded depot by depot, and gets no package
/// script, since updating it would undo the pin.
/// </para>
/// </remarks>
public sealed class SteamImportExecutor(
    SteamLibraryClient store,
    ISteamWebApiService steamCmdNet,
    ISteamContentUpdater updater,
    SteamArtwork artwork,
    SteamSettingsStore settings,
    SteamImportMapStore imports,
    IPackageImporter importer,
    IRedistributableProvider redistributables,
    IGameProvider games,
    ILogger<SteamImportExecutor> logger) : ISteamImportExecutor
{
    public const string Author = "LANCommander.Plugins.Steam";

    public async Task<SteamImportOutcome> ExecuteAsync(
        SteamImportJobSnapshot job,
        ISteamImportReporter reporter,
        CancellationToken cancellationToken)
    {
        var options = settings.Current;
        var build = job.Build ?? SteamBuildChoice.Latest;
        var packageScript = job.IncludePackageScript && !build.IsPinned;
        var work = Path.Combine(settings.WorkDirectory, job.Id.ToString("N"));
        var download = packageScript ? updater.PackageDirectory(job.AppId, build.SteamBranch) : Path.Combine(work, "download");
        var package = Path.Combine(work, "package.lcx");
        var warnings = new List<string>();
        var succeeded = false;

        void Warn(string warning)
        {
            warnings.Add(warning);
            reporter.Warning(warning);
        }

        try
        {
            // Resolve
            var details = await DetailsAsync(job.AppId, Warn, cancellationToken);

            if (details?.Platforms is { Windows: false })
                throw new SteamImportException($"{details.Name ?? job.Title} has no Windows version on Steam.");

            var title = string.IsNullOrWhiteSpace(details?.Name) ? job.Title : details.Name.Trim();

            reporter.Identified(title);

            var info = await AppInfoAsync(job.AppId, Warn);
            var gameId = await PreviousGameAsync(job.AppId, cancellationToken);
            var links = await RedistributablesAsync(options.Redistributables, Warn, cancellationToken);

            if (job.IncludePackageScript && build.IsPinned)
                Warn("A build pinned to depot manifests gets no package script, since updating it from Steam would replace it with the latest build.");

            // Download
            reporter.Stage(SteamImportStage.Downloading, "Downloading with SteamCMD");

            var downloadProgress = new SynchronousProgress<SteamAppDownloadProgress>(update =>
                reporter.Progress(update.BytesCompleted, update.BytesTotal, Describe(update)));

            var content = build.IsPinned
                ? await updater.DownloadManifestsAsync(
                    job.AppId,
                    job.Username,
                    build.Manifests!,
                    string.IsNullOrWhiteSpace(build.Version) ? "Custom" : build.Version.Trim(),
                    download,
                    downloadProgress,
                    cancellationToken)
                : await updater.UpdateAsync(
                    job.AppId,
                    job.Username,
                    download,
                    validate: false,
                    downloadProgress,
                    cancellationToken,
                    branch: build.SteamBranch,
                    branchPassword: build.SteamBranch is null ? null : build.BranchPassword);

            reporter.Build(content.BuildId);

            // Package
            var id = gameId ?? Guid.NewGuid();
            var manifest = SteamGameManifest.Build(new SteamManifestSource(job.AppId, title, content.BuildId, id, details, info, links));

            if (manifest.Actions.Count == 0)
                Warn("Steam lists no way to launch the game on Windows, so it has no play action. Add one on the game's page.");

            reporter.Stage(SteamImportStage.Packaging, "Downloading trailers, screenshots and artwork");

            var media = await artwork.GetAsync(id, job.AppId, details, job.IconUrl, Path.Combine(work, "media"), cancellationToken);

            if (media.Count == 0)
                Warn("The Steam store had no artwork for the game.");
            else if (details?.Movies is { Count: > 0 } movies && media.Count(item => item.Record.Type == MediaType.Video) < movies.Count)
                Warn("Some of the game's trailers are only on Steam as streams, which can't be imported, so they were left out.");

            reporter.Stage(SteamImportStage.Packaging, "Building package");

            var scripts = packageScript
                ? [PackageScriptFor(id, job, build)]
                : new List<LcxScript>();

            await LcxWriter.WriteAsync(
                package,
                manifest,
                content.ContentDirectory,
                content.BuildId,
                media,
                scripts,
                Author,
                new SynchronousProgress<LcxProgress>(update => reporter.Progress(
                    update.BytesCompleted,
                    update.BytesTotal,
                    $"{update.FilesCompleted:N0} of {update.FilesTotal:N0} files")),
                cancellationToken);

            // A download only this import needed is in the package now; free the space before the
            // server copies the archive out of it.
            if (!packageScript && !options.KeepWorkFiles)
                DeleteDirectory(download);

            // Import
            reporter.Stage(SteamImportStage.Importing, "Importing into LANCommander");

            var imported = await importer.ImportFileAsync(package, job.StorageLocationId, ManifestType.Game, cancellationToken);

            imports.Record(new SteamImportRecord
            {
                AppId = job.AppId,
                GameId = imported.RecordId,
                Title = title,
                Version = content.BuildId,
                ImportedOn = DateTimeOffset.UtcNow,
            });

            succeeded = true;

            return new SteamImportOutcome(imported.RecordId, content.BuildId, warnings);
        }
        catch (SteamAppDownloadException exception)
        {
            throw new SteamImportException(exception.Message, exception);
        }
        finally
        {
            CleanUp(work, keepDownload: !succeeded && !cancellationToken.IsCancellationRequested, options.KeepWorkFiles);
        }
    }

    private static LcxScript PackageScriptFor(Guid gameId, SteamImportJobSnapshot job, SteamBuildChoice build)
        => new(
            new Sdk.Script
            {
                // The same each import, so importing again replaces the script rather than adding one
                Id = SteamGameManifest.StableId(gameId, "package-script"),
                Type = ScriptType.Package,
                Name = PackageScript.Name,
                Description = build.SteamBranch is { } branch
                    ? $"Packages the latest Steam build of app {job.AppId} on its {branch} branch."
                    : $"Packages the latest Steam build of app {job.AppId}.",
                RequiresAdmin = false,
                Platforms = RuntimePlatform.Windows,
            },
            PackageScript.Compose(
                job.AppId,
                string.IsNullOrWhiteSpace(job.Username) ? null : job.Username,
                build.SteamBranch,
                build.SteamBranch is null ? null : build.BranchPassword));

    private async Task<SteamAppDetails?> DetailsAsync(uint appId, Action<string> warn, CancellationToken cancellationToken)
    {
        try
        {
            var details = await store.GetAppDetailsAsync(appId, cancellationToken);

            if (details is null)
                warn("The Steam store has no page for the game, so it was imported without a description, companies or genres.");

            return details;
        }
        catch (Exception exception) when (SteamLibraryClient.IsConnectionFailure(exception, cancellationToken) || exception is System.Text.Json.JsonException)
        {
            warn($"The Steam store could not be read ({exception.Message}), so the game was imported without its details.");

            return null;
        }
    }

    /// <summary>The game's app info, which holds its launch options.</summary>
    private async Task<AppInfo?> AppInfoAsync(uint appId, Action<string> warn)
    {
        try
        {
            return await steamCmdNet.GetAppInfo(appId);
        }
        catch (Exception exception) when (SteamLibraryClient.IsConnectionFailure(exception) || exception is System.Text.Json.JsonException or NotSupportedException)
        {
            logger.LogWarning(exception, "Could not read the app info of Steam app {AppId}", appId);

            warn("The game's launch options could not be read, so it has no play action. Add one on the game's page.");

            return null;
        }
    }

    /// <summary>The game an earlier import of the app became, if it is still on the server.</summary>
    private async Task<Guid?> PreviousGameAsync(uint appId, CancellationToken cancellationToken)
    {
        if (imports.Get(appId) is { } record && await games.GetAsync(record.GameId, cancellationToken) is { } remembered)
            return remembered.Id;

        var found = await games.FindByExternalIdAsync(
            SteamGameManifest.ExternalIdProvider,
            appId.ToString(CultureInfo.InvariantCulture),
            cancellationToken);

        return found?.Id;
    }

    /// <summary>
    /// Looks up the redistributables the settings ask for, dropping any removed from the server
    /// since they were chosen.
    /// </summary>
    private async Task<IReadOnlyList<(Guid Id, string Name)>> RedistributablesAsync(
        IReadOnlyList<Guid> ids,
        Action<string> warn,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];

        var available = await redistributables.GetAsync(cancellationToken);
        var links = available
            .Where(redistributable => ids.Contains(redistributable.Id))
            .Select(redistributable => (redistributable.Id, redistributable.Name))
            .ToList();

        if (links.Count < ids.Count)
            warn(ids.Count - links.Count == 1
                ? "1 redistributable chosen in the settings is no longer on the server and was not linked."
                : $"{ids.Count - links.Count} redistributables chosen in the settings are no longer on the server and were not linked.");

        return links;
    }

    private static string Describe(SteamAppDownloadProgress update)
        => string.IsNullOrWhiteSpace(update.Message)
            ? "Downloading with SteamCMD"
            : char.ToUpperInvariant(update.Message[0]) + update.Message[1..];

    private void CleanUp(string work, bool keepDownload, bool keepEverything)
    {
        if (keepEverything)
            return;

        try
        {
            if (!Directory.Exists(work))
                return;

            var download = Path.GetFullPath(Path.Combine(work, "download"));

            foreach (var entry in Directory.EnumerateFileSystemEntries(work))
            {
                if (keepDownload && string.Equals(Path.GetFullPath(entry), download, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (Directory.Exists(entry))
                    Directory.Delete(entry, recursive: true);
                else
                    File.Delete(entry);
            }

            if (!Directory.EnumerateFileSystemEntries(work).Any())
                Directory.Delete(work);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not clean up {Directory}: {Message}", work, exception.Message);
        }
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
