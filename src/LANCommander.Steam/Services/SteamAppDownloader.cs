using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace LANCommander.Steam.Services;

/// <summary>How far a download has got.</summary>
/// <param name="Fraction">Between 0 and 1, or null while SteamCMD has not said.</param>
/// <param name="BytesCompleted">Bytes of the current stage done.</param>
/// <param name="BytesTotal">Bytes the current stage has to do.</param>
/// <param name="Message">What SteamCMD is doing, e.g. <c>downloading</c> or <c>verifying install</c>.</param>
public readonly record struct SteamAppDownloadProgress(double? Fraction, long BytesCompleted, long BytesTotal, string Message);

/// <summary>What a finished download left behind.</summary>
/// <param name="BuildId">The Steam build now installed.</param>
/// <param name="InstallDirectory">Where it was installed.</param>
public sealed record SteamAppDownloadResult(string BuildId, string InstallDirectory);

/// <summary>Raised when SteamCMD could not download an app, with SteamCMD's own reason where it gave one.</summary>
public sealed class SteamAppDownloadException(string message) : Exception(message);

/// <summary>
/// Downloads or updates an app with SteamCMD, reporting progress and honouring cancellation.
/// </summary>
/// <remarks>
/// SteamCMD keeps what it knows about an install in <c>steamapps</c> inside the install directory,
/// which is what makes a second download of the same app an incremental update.
/// </remarks>
public static partial class SteamAppDownloader
{
    /// <summary>Where SteamCMD records an app's install, relative to the install directory.</summary>
    public const string StateDirectoryName = "steamapps";

    /// <param name="steamCmdPath">The SteamCMD executable.</param>
    /// <param name="appId">The app to download.</param>
    /// <param name="installDirectory">Where to install it.</param>
    /// <param name="username">
    /// The account to sign in as, which SteamCMD must already have a cached sign-in for. Null signs in
    /// anonymously.
    /// </param>
    /// <param name="platform">
    /// The platform whose depots are downloaded (<c>windows</c>, <c>linux</c> or <c>macos</c>),
    /// whatever the server runs on. Null downloads the server's own.
    /// </param>
    /// <param name="validate">Check every installed file against Steam's manifest.</param>
    /// <param name="progress">Receives progress.</param>
    /// <param name="logger">Receives SteamCMD's output.</param>
    /// <param name="cancellationToken">Stops SteamCMD.</param>
    /// <param name="branch">The branch to download, or null for the current release.</param>
    /// <param name="branchPassword">The branch's password, when it has one.</param>
    /// <exception cref="SteamAppDownloadException">SteamCMD failed.</exception>
    public static async Task<SteamAppDownloadResult> DownloadAsync(
        string steamCmdPath,
        uint appId,
        string installDirectory,
        string? username,
        string? platform = "windows",
        bool validate = false,
        IProgress<SteamAppDownloadProgress>? progress = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default,
        string? branch = null,
        string? branchPassword = null)
    {
        if (!string.IsNullOrWhiteSpace(username) && !Username().IsMatch(username))
            throw new ArgumentException("Invalid username", nameof(username));

        if (!string.IsNullOrWhiteSpace(branch) && !IsValidBranch(branch))
            throw new ArgumentException("Invalid branch", nameof(branch));

        if (!string.IsNullOrEmpty(branchPassword) && !IsValidBranchPassword(branchPassword))
            throw new ArgumentException("Branch passwords can't contain spaces or quotes", nameof(branchPassword));

        if (string.IsNullOrWhiteSpace(steamCmdPath) || !File.Exists(steamCmdPath))
            throw new SteamAppDownloadException("SteamCMD could not be found. Install it, or set its path, under Steam on the Accounts tab.");

        installDirectory = Path.GetFullPath(installDirectory);

        Directory.CreateDirectory(installDirectory);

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

        if (!string.IsNullOrWhiteSpace(platform))
        {
            start.ArgumentList.Add("+@sSteamCmdForcePlatformType");
            start.ArgumentList.Add(platform);
        }

        // The install directory has to be set before signing in
        start.ArgumentList.Add("+force_install_dir");
        start.ArgumentList.Add(installDirectory);
        start.ArgumentList.Add("+login");
        start.ArgumentList.Add(string.IsNullOrWhiteSpace(username) ? "anonymous" : username);
        start.ArgumentList.Add("+app_update");
        start.ArgumentList.Add(appId.ToString(CultureInfo.InvariantCulture));

        if (!string.IsNullOrWhiteSpace(branch) && !string.Equals(branch, SteamBranch.Public, StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("-beta");
            start.ArgumentList.Add(branch);

            if (!string.IsNullOrEmpty(branchPassword))
            {
                start.ArgumentList.Add("-betapassword");
                start.ArgumentList.Add(branchPassword);
            }
        }

        if (validate)
            start.ArgumentList.Add("validate");

        start.ArgumentList.Add("+quit");

        // One session signed in as an account at a time; see SteamCmdAccountLock
        using var account = await SteamCmdAccountLock.AcquireAsync(username, cancellationToken);

        SteamCmdEnvironment.Apply(start, username);

        using var process = new Process { StartInfo = start };

        string? error = null;
        var succeeded = false;

        void OnLine(string line)
        {
            logger?.LogDebug("SteamCMD: {Line}", line);

            if (Parse(line) is { } update)
                progress?.Report(update);

            if (line.Contains($"Success! App '{appId}'", StringComparison.OrdinalIgnoreCase))
                succeeded = true;

            if (Failure(line) is { } failure)
                error = failure;
        }

        process.Start();

        // SteamCMD can stop to ask for a Steam Guard code or a password; with nothing to read, it
        // gives up instead of waiting forever.
        process.StandardInput.Close();

        var stdout = ReadLinesAsync(process.StandardOutput.BaseStream, OnLine, cancellationToken);
        var stderr = ReadLinesAsync(process.StandardError.BaseStream, OnLine, cancellationToken);

        try
        {
            await Task.WhenAll(stdout, stderr, process.WaitForExitAsync(cancellationToken));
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

        var buildId = ReadBuildId(installDirectory, appId);

        if (succeeded && buildId is not null)
            return new SteamAppDownloadResult(buildId, installDirectory);

        throw new SteamAppDownloadException(error is not null
            ? $"SteamCMD could not download app {appId}: {error}"
            : $"SteamCMD could not download app {appId} (exit code {process.ExitCode}). Check the server log for its output.");
    }

    /// <summary>Whether a branch name is one SteamCMD can be given safely.</summary>
    public static bool IsValidBranch(string branch) => Branch().IsMatch(branch);

    /// <summary>Whether a branch password is one SteamCMD can be given safely.</summary>
    public static bool IsValidBranchPassword(string password) => BranchPassword().IsMatch(password);

    /// <summary>The build of an app installed in a directory, from SteamCMD's manifest, or null.</summary>
    public static string? ReadBuildId(string installDirectory, uint appId)
    {
        var manifest = Path.Combine(installDirectory, StateDirectoryName, $"appmanifest_{appId}.acf");

        if (!File.Exists(manifest))
            return null;

        var match = BuildId().Match(File.ReadAllText(manifest));

        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Reads progress out of a line of SteamCMD output.</summary>
    internal static SteamAppDownloadProgress? Parse(string line)
    {
        // Update state (0x61) downloading, progress: 12.34 (1234 / 5678)
        var match = Progress().Match(line);

        if (!match.Success)
            return null;

        long.TryParse(match.Groups["done"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var done);
        long.TryParse(match.Groups["total"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var total);

        double? fraction = total > 0 ? Math.Clamp((double)done / total, 0, 1) : null;

        return new SteamAppDownloadProgress(fraction, done, total, match.Groups["state"].Value.Trim());
    }

    /// <summary>Recognises the lines SteamCMD explains a failure with.</summary>
    internal static string? Failure(string line)
    {
        if (line.Contains("No subscription", StringComparison.OrdinalIgnoreCase))
            return "the account does not own it.";

        if (line.Contains("Invalid beta", StringComparison.OrdinalIgnoreCase) || line.Contains("beta password", StringComparison.OrdinalIgnoreCase))
            return "Steam did not accept the branch or its password.";

        if (DepotFailed().Match(line) is { Success: true } depot)
            return depot.Groups[1].Value.Trim();

        if (line.Contains("Cached credentials not found", StringComparison.OrdinalIgnoreCase)
            || line.Contains("password:", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Steam Guard", StringComparison.OrdinalIgnoreCase)
            || line.Contains("Login Failure", StringComparison.OrdinalIgnoreCase))
            return "the account is not signed in. Sign in again under Steam, on the Accounts tab.";

        var error = Error().Match(line);

        return error.Success ? error.Groups[1].Value.Trim() : null;
    }

    /// <summary>
    /// Calls <paramref name="onLine"/> for each line, splitting on carriage returns too, since that is
    /// how SteamCMD rewrites its progress line.
    /// </summary>
    internal static async Task ReadLinesAsync(Stream stream, Action<string> onLine, CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

        var line = new StringBuilder();
        var buffer = new char[1024];
        int read;

        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] is '\r' or '\n')
                {
                    if (line.Length > 0)
                        onLine(SteamCmdOutput.Clean(line.ToString()));

                    line.Clear();
                }
                else
                {
                    line.Append(buffer[i]);
                }
            }
        }

        if (line.Length > 0)
            onLine(SteamCmdOutput.Clean(line.ToString()));
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_]+$")]
    private static partial Regex Username();

    [GeneratedRegex(@"^[A-Za-z0-9_.\-]{1,64}$")]
    private static partial Regex Branch();

    [GeneratedRegex(@"^[^\s""']{1,128}$")]
    private static partial Regex BranchPassword();

    [GeneratedRegex(@"Update state \(0x[0-9a-fA-F]+\)\s*(?<state>[^,]+),\s*progress:\s*[\d.]+\s*\((?<done>\d+)\s*/\s*(?<total>\d+)\)", RegexOptions.IgnoreCase)]
    private static partial Regex Progress();

    [GeneratedRegex(@"Depot download failed\s*:\s*(.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex DepotFailed();

    [GeneratedRegex(@"ERROR!\s*(.+)$")]
    private static partial Regex Error();

    [GeneratedRegex(@"""buildid""\s+""(\d+)""", RegexOptions.IgnoreCase)]
    private static partial Regex BuildId();
}
