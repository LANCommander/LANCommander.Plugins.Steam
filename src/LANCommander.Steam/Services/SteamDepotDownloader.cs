using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LANCommander.Steam.Services;

/// <summary>A depot to download at a given manifest.</summary>
/// <param name="DepotId">The depot.</param>
/// <param name="ManifestId">The manifest: which version of the depot's files.</param>
public readonly record struct SteamDepotManifest(uint DepotId, ulong ManifestId);

/// <summary>
/// Downloads an app's depots at exact manifests with SteamCMD's <c>download_depot</c>, which is how
/// a build no branch points at any more is downloaded.
/// </summary>
/// <remarks>
/// <c>download_depot</c> ignores <c>force_install_dir</c> and puts each depot under SteamCMD's own
/// <c>steamapps/content</c>, so the files are moved into the destination afterwards, depot by depot
/// in the order given, a later depot's file replacing an earlier one's.
/// </remarks>
public static partial class SteamDepotDownloader
{
    /// <param name="steamCmdPath">The SteamCMD executable.</param>
    /// <param name="appId">The app the depots belong to.</param>
    /// <param name="depots">The depots and manifests to download.</param>
    /// <param name="destination">Where the files end up.</param>
    /// <param name="username">The account that owns the app, which SteamCMD must have a cached sign-in for. Null signs in anonymously.</param>
    /// <param name="progress">Receives progress, a depot at a time.</param>
    /// <param name="logger">Receives SteamCMD's output.</param>
    /// <param name="cancellationToken">Stops SteamCMD.</param>
    /// <exception cref="SteamAppDownloadException">SteamCMD failed.</exception>
    public static async Task DownloadAsync(
        string steamCmdPath,
        uint appId,
        IReadOnlyList<SteamDepotManifest> depots,
        string destination,
        string? username,
        IProgress<SteamAppDownloadProgress>? progress = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        if (depots.Count == 0)
            throw new ArgumentException("No depots to download", nameof(depots));

        if (!string.IsNullOrWhiteSpace(username) && !Username().IsMatch(username))
            throw new ArgumentException("Invalid username", nameof(username));

        if (string.IsNullOrWhiteSpace(steamCmdPath) || !File.Exists(steamCmdPath))
            throw new SteamAppDownloadException("SteamCMD could not be found. Install it, or set its path, under Steam on the Accounts tab.");

        destination = Path.GetFullPath(destination);

        Directory.CreateDirectory(destination);

        var start = new ProcessStartInfo
        {
            FileName = steamCmdPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        start.ArgumentList.Add("+@sSteamCmdForcePlatformType");
        start.ArgumentList.Add("windows");
        start.ArgumentList.Add("+login");
        start.ArgumentList.Add(string.IsNullOrWhiteSpace(username) ? "anonymous" : username);

        foreach (var depot in depots)
        {
            start.ArgumentList.Add("+download_depot");
            start.ArgumentList.Add(appId.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(depot.DepotId.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(depot.ManifestId.ToString(CultureInfo.InvariantCulture));
        }

        start.ArgumentList.Add("+quit");

        // One session signed in as an account at a time; see SteamCmdAccountLock
        using var account = await SteamCmdAccountLock.AcquireAsync(username, cancellationToken);

        SteamCmdEnvironment.Apply(start, username);

        using var process = new Process { StartInfo = start };

        var completed = new Dictionary<uint, string>();
        string? error = null;

        void OnLine(string line)
        {
            logger?.LogDebug("SteamCMD: {Line}", line);

            lock (completed)
            {
                if (Downloading().Match(line) is { Success: true } downloading)
                    progress?.Report(new SteamAppDownloadProgress(
                        (double)completed.Count / depots.Count,
                        completed.Count,
                        depots.Count,
                        $"downloading depot {downloading.Groups[1].Value} ({completed.Count + 1} of {depots.Count})"));

                if (Complete().Match(line) is { Success: true } complete
                    && DepotFolder().Match(complete.Groups[1].Value) is { Success: true } folder
                    && uint.TryParse(folder.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var depotId))
                {
                    completed[depotId] = complete.Groups[1].Value;

                    progress?.Report(new SteamAppDownloadProgress(
                        (double)completed.Count / depots.Count,
                        completed.Count,
                        depots.Count,
                        $"downloaded {completed.Count} of {depots.Count} depots"));
                }

                if (SteamAppDownloader.Failure(line) is { } failure)
                    error ??= failure;
            }
        }

        process.Start();

        // Nothing to answer a password or Steam Guard prompt with, so SteamCMD gives up instead
        process.StandardInput.Close();

        try
        {
            await Task.WhenAll(
                SteamAppDownloader.ReadLinesAsync(process.StandardOutput.BaseStream, OnLine, cancellationToken),
                SteamAppDownloader.ReadLinesAsync(process.StandardError.BaseStream, OnLine, cancellationToken),
                process.WaitForExitAsync(cancellationToken));
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already gone
            }

            throw;
        }

        var missing = depots.Where(depot => !completed.ContainsKey(depot.DepotId)).ToList();

        if (missing.Count > 0)
            throw new SteamAppDownloadException(error is not null
                ? $"SteamCMD could not download depot {missing[0].DepotId} at manifest {missing[0].ManifestId}: {error}"
                : $"SteamCMD could not download depot {missing[0].DepotId} at manifest {missing[0].ManifestId}. Check the manifest id, and the server log for SteamCMD's output.");

        progress?.Report(new SteamAppDownloadProgress(null, 0, 0, "moving the files into place"));

        foreach (var depot in depots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            MoveContents(completed[depot.DepotId], destination);
        }
    }

    /// <summary>Moves everything in <paramref name="source"/> into <paramref name="destination"/>, then removes it.</summary>
    internal static void MoveContents(string source, string destination)
    {
        source = Path.GetFullPath(source);

        if (!Directory.Exists(source))
            return;

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);

            // SteamCMD's own record of the depot, which is no part of the game
            if (relative.StartsWith(".DepotDownloader", StringComparison.OrdinalIgnoreCase))
                continue;

            var target = Path.Combine(destination, relative);

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);

            // Moves within a volume, and copies across volumes
            File.Move(file, target, overwrite: true);
        }

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories).OrderByDescending(path => path.Length))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));

        Directory.Delete(source, recursive: true);
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_]+$")]
    private static partial Regex Username();

    // Downloading depot 1006 (4 files, 35 MB) ...
    [GeneratedRegex(@"Downloading depot (\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex Downloading();

    // Depot download complete : "C:\steamcmd\steamapps\content\app_1007\depot_1006" (manifest 4559160656493359681)
    [GeneratedRegex(@"Depot download complete\s*:\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Complete();

    [GeneratedRegex(@"depot_(\d+)[\\/]*$", RegexOptions.IgnoreCase)]
    private static partial Regex DepotFolder();
}
