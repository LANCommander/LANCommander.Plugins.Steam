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

/// <summary>A license on a Steam account, as <c>licenses_print</c> lists it.</summary>
/// <param name="PackageId">The package the license is for.</param>
/// <param name="Active">Whether the license is in force.</param>
/// <param name="Borrowed">Lent through family sharing rather than owned.</param>
/// <param name="AppIds">The apps in the package; only the first 32 when <paramref name="Truncated"/>.</param>
/// <param name="Truncated">SteamCMD cut the list of apps short.</param>
public sealed record SteamLicense(uint PackageId, bool Active, bool Borrowed, IReadOnlyList<uint> AppIds, bool Truncated)
{
    /// <summary>Whether the account owns what the license grants. Package 0 is Steam's own free apps.</summary>
    public bool Owned => Active && !Borrowed && PackageId != 0;
}

/// <summary>What SteamCMD's app info says about an app.</summary>
/// <param name="AppId">The app.</param>
/// <param name="Name">Its name.</param>
/// <param name="Type">Steam's kind of app, e.g. <c>Game</c>, <c>DLC</c> or <c>Tool</c>.</param>
/// <param name="OsList">The platforms it runs on, e.g. <c>windows,linux</c>, if Steam says.</param>
/// <param name="IconHash">Names its library icon, if it has one.</param>
/// <param name="Size">The installed size of its Windows files, if Steam lists their depots.</param>
/// <param name="ChangeNumber">Steam's change number for the app's info.</param>
public sealed record SteamAppSummary(
    uint AppId,
    string Name,
    string Type,
    string? OsList,
    string? IconHash,
    long? Size,
    string? ChangeNumber)
{
    public bool IsGame => string.Equals(Type, "Game", StringComparison.OrdinalIgnoreCase);

    public string? IconUrl => string.IsNullOrWhiteSpace(IconHash)
        ? null
        : $"https://media.steampowered.com/steamcommunity/public/images/apps/{AppId}/{IconHash}.jpg";
}

/// <summary>A branch of an app on Steam: a build the developer has published under a name.</summary>
/// <param name="Name">The branch, e.g. <c>public</c> for the current release or <c>previous_version</c>.</param>
/// <param name="BuildId">The build the branch is at.</param>
/// <param name="Description">What the developer says the branch is, if anything.</param>
/// <param name="UpdatedOn">When the branch got the build it is at.</param>
/// <param name="PasswordRequired">Whether downloading the branch needs its password.</param>
/// <param name="Size">The installed size of its Windows files, if Steam says.</param>
public sealed record SteamBranch(
    string Name,
    string? BuildId,
    string? Description,
    DateTimeOffset? UpdatedOn,
    bool PasswordRequired,
    long? Size)
{
    public const string Public = "public";

    public bool IsPublic => string.Equals(Name, Public, StringComparison.OrdinalIgnoreCase);
}

/// <summary>A depot of an app's Windows files, and the manifest each branch has it at.</summary>
/// <param name="Id">The depot.</param>
/// <param name="Name">What the developer calls it, if anything.</param>
/// <param name="Manifests">The manifest id of the depot on each branch Steam says, by branch.</param>
public sealed record SteamDepot(uint Id, string? Name, IReadOnlyDictionary<string, string> Manifests);

/// <summary>The builds of an app that can be downloaded: its branches, and its Windows depots.</summary>
public sealed record SteamAppBuilds(uint AppId, IReadOnlyList<SteamBranch> Branches, IReadOnlyList<SteamDepot> Depots);

/// <summary>Raised when SteamCMD could not read an account's library, with SteamCMD's reason where it gave one.</summary>
public sealed class SteamLibraryReadException(string message) : Exception(message);

/// <summary>
/// Lists what a Steam account owns through SteamCMD, signed in as the account, so no Web API key or
/// public profile is needed.
/// </summary>
/// <remarks>
/// SteamCMD has to have a cached sign-in for the account.
/// </remarks>
public static partial class SteamCmdLibraryReader
{
    /// <summary>The apps the account owns outright: active licenses, family sharing left out.</summary>
    /// <exception cref="SteamLibraryReadException">SteamCMD could not sign in or list the licenses.</exception>
    public static async Task<IReadOnlyList<uint>> GetOwnedAppIdsAsync(
        string steamCmdPath,
        string username,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var (output, error) = await RunAsync(steamCmdPath, username, ["+licenses_print"], logger, null, cancellationToken);
        var licenses = ParseLicenses(output);

        if (licenses.Count == 0)
            throw new SteamLibraryReadException(error is not null
                ? $"SteamCMD could not list the licenses of {username}: {error}"
                : $"SteamCMD listed no licenses for {username}. Check the server log for its output.");

        var owned = licenses.Where(license => license.Owned).ToList();
        var apps = new HashSet<uint>(owned.SelectMany(license => license.AppIds));

        // SteamCMD stops listing a package's apps at 32; the package's own info has them all
        var truncated = owned.Where(license => license.Truncated).Select(license => license.PackageId).Distinct().ToList();

        if (truncated.Count > 0)
        {
            var (packages, _) = await RunScriptAsync(
                steamCmdPath,
                username,
                truncated.Select(id => $"package_info_print {id.ToString(CultureInfo.InvariantCulture)}"),
                logger,
                null,
                cancellationToken);

            foreach (var app in ParsePackageApps(packages).Values.SelectMany(ids => ids))
                apps.Add(app);
        }

        return apps.Order().ToList();
    }

    /// <summary>
    /// The app info of each app, in one SteamCMD session; around a quarter of a second an app. Apps
    /// Steam has no info for are left out.
    /// </summary>
    /// <param name="progress">Receives how many apps have been read so far.</param>
    public static async Task<IReadOnlyList<SteamAppSummary>> GetAppInfoAsync(
        string steamCmdPath,
        string username,
        IReadOnlyCollection<uint> appIds,
        IProgress<int>? progress = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        if (appIds.Count == 0)
            return [];

        var read = 0;

        void OnLine(string line)
        {
            if (line.StartsWith("AppID :", StringComparison.Ordinal))
                progress?.Report(++read);
        }

        // Much app info is public, so this signs in anonymously first and leaves the account free
        // for downloads. One session however many apps: several side by side stall each other.
        var (output, _) = await RunScriptAsync(
            steamCmdPath,
            "anonymous",
            appIds.Select(id => $"app_info_print {id.ToString(CultureInfo.InvariantCulture)}"),
            logger,
            OnLine,
            cancellationToken);

        var summaries = new Dictionary<uint, SteamAppSummary>();

        foreach (var summary in ParseAppInfo(output))
            summaries.TryAdd(summary.AppId, summary);

        // Steam denies an anonymous session the info of many apps, and gives it to the account
        // that owns them
        var missing = appIds.Where(id => !summaries.ContainsKey(id)).Distinct().ToList();

        if (missing.Count > 0 && !string.Equals(username, "anonymous", StringComparison.OrdinalIgnoreCase))
        {
            logger?.LogInformation(
                "Steam gave an anonymous session the info of {Read} of {Count} apps; reading the other {Missing} as {Username}",
                summaries.Count,
                appIds.Count,
                missing.Count,
                username);

            var (owned, _) = await RunScriptAsync(
                steamCmdPath,
                username,
                missing.Select(id => $"app_info_print {id.ToString(CultureInfo.InvariantCulture)}"),
                logger,
                OnLine,
                cancellationToken);

            foreach (var summary in ParseAppInfo(owned))
                summaries.TryAdd(summary.AppId, summary);
        }

        return summaries.Values.OrderBy(summary => summary.AppId).ToList();
    }

    /// <summary>
    /// The branches and Windows depots of an app, from its app info: read anonymously, then as the
    /// account that owns the app when Steam denies an anonymous session. Null when Steam has no info
    /// for it.
    /// </summary>
    public static async Task<SteamAppBuilds?> GetBuildsAsync(
        string steamCmdPath,
        uint appId,
        string? username = null,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        var builds = await ReadBuildsAsync("anonymous");

        if (builds is null && !string.IsNullOrWhiteSpace(username) && !string.Equals(username, "anonymous", StringComparison.OrdinalIgnoreCase))
            builds = await ReadBuildsAsync(username);

        return builds;

        async Task<SteamAppBuilds?> ReadBuildsAsync(string account)
        {
            var (output, _) = await RunAsync(
                steamCmdPath,
                account,
                ["+app_info_print", appId.ToString(CultureInfo.InvariantCulture)],
                logger,
                null,
                cancellationToken);

            return ParseBuilds(output).FirstOrDefault(read => read.AppId == appId);
        }
    }

    /// <summary>
    /// Starts SteamCMD and quits, which is all a fresh install needs to download the rest of itself.
    /// </summary>
    public static async Task RunAnonymousAsync(string steamCmdPath, CancellationToken cancellationToken = default)
    {
        var start = new ProcessStartInfo
        {
            FileName = steamCmdPath,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        start.ArgumentList.Add("+quit");

        SteamCmdEnvironment.Apply(start, null);

        using var process = new Process { StartInfo = start };

        process.Start();
        process.StandardInput.Close();

        try
        {
            await Task.WhenAll(
                process.StandardOutput.ReadToEndAsync(cancellationToken),
                process.StandardError.ReadToEndAsync(cancellationToken),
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
            }

            throw;
        }
    }

    /// <summary>
    /// The accounts SteamCMD remembers signing in as, from its <c>config/config.vdf</c>. Their sign-in
    /// may have expired since.
    /// </summary>
    public static IReadOnlyList<string> RememberedAccounts(string steamCmdPath)
    {
        try
        {
            return SteamCmdEnvironment.ConfigFiles(steamCmdPath)
                .Where(File.Exists)
                .SelectMany(config => ParseRememberedAccounts(File.ReadAllText(config)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    internal static IReadOnlyList<string> ParseRememberedAccounts(string config)
    {
        if (Vdf.ParseBlock(config) is not { } root)
            return [];

        // InstallConfigStore > Software > Valve > Steam > Accounts; keys are case insensitive
        var accounts = root.Node.Child("Software")?.Child("Valve")?.Child("Steam")?.Child("Accounts");

        return accounts?.Children()
                   .Select(account => account.Key)
                   .Where(name => Username().IsMatch(name))
                   .ToList()
               ?? [];
    }

    /// <summary>Reads <c>licenses_print</c> output.</summary>
    internal static IReadOnlyList<SteamLicense> ParseLicenses(string output)
    {
        var licenses = new List<SteamLicense>();

        uint? package = null;
        string? state = null;

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();

            if (LicenseHeader().Match(line) is { Success: true } header)
            {
                package = uint.Parse(header.Groups[1].Value, CultureInfo.InvariantCulture);
                state = null;
            }
            else if (package is not null && line.StartsWith("- State", StringComparison.Ordinal))
            {
                state = line;
            }
            else if (package is not null && line.StartsWith("- Apps", StringComparison.Ordinal))
            {
                var list = line[(line.IndexOf(':') + 1)..];
                var total = list.IndexOf('(');

                if (total >= 0)
                    list = list[..total];

                var apps = list
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(id => uint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var app) ? app : (uint?)null)
                    .OfType<uint>()
                    .ToList();

                var status = state?[(state.IndexOf(':') + 1)..] ?? "";

                licenses.Add(new SteamLicense(
                    package.Value,
                    Active: status.TrimStart().StartsWith("Active", StringComparison.OrdinalIgnoreCase),
                    Borrowed: status.Contains("Borrowed", StringComparison.OrdinalIgnoreCase),
                    apps,
                    Truncated: list.Contains("...", StringComparison.Ordinal)));

                package = null;
            }
        }

        return licenses;
    }

    /// <summary>Reads the apps of each package out of <c>package_info_print</c> output.</summary>
    internal static IReadOnlyDictionary<uint, IReadOnlyList<uint>> ParsePackageApps(string output)
    {
        var packages = new Dictionary<uint, IReadOnlyList<uint>>();

        foreach (var (id, text) in Sections(output, PackageHeader()))
        {
            if (Vdf.ParseBlock(text) is not { } block || block.Node.Child("appids") is not { } apps)
                continue;

            packages[id] = apps.Values()
                .Select(value => uint.TryParse(value.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var app) ? app : (uint?)null)
                .OfType<uint>()
                .ToList();
        }

        return packages;
    }

    /// <summary>Reads <c>app_info_print</c> output for any number of apps.</summary>
    internal static IReadOnlyList<SteamAppSummary> ParseAppInfo(string output)
    {
        var summaries = new List<SteamAppSummary>();

        foreach (var (id, text) in Sections(output, AppHeader()))
        {
            if (Vdf.ParseBlock(text) is not { } block)
                continue;

            var info = block.Node;
            var name = info.Path("common", "name");

            if (string.IsNullOrWhiteSpace(name))
                continue;

            var change = AppHeader().Match(text) is { Success: true } header ? header.Groups[2].Value : null;

            summaries.Add(new SteamAppSummary(
                id,
                name.Trim(),
                info.Path("common", "type") ?? "",
                info.Path("common", "oslist"),
                info.Path("common", "icon"),
                WindowsSize(info.Child("depots")),
                change));
        }

        return summaries;
    }

    /// <summary>Reads the branches and Windows depots out of <c>app_info_print</c> output.</summary>
    internal static IReadOnlyList<SteamAppBuilds> ParseBuilds(string output)
    {
        var apps = new List<SteamAppBuilds>();

        foreach (var (id, text) in Sections(output, AppHeader()))
        {
            if (Vdf.ParseBlock(text) is not { } block)
                continue;

            var depots = block.Node.Child("depots");

            var branches = (depots?.Child("branches")?.Children() ?? [])
                .Select(branch => new SteamBranch(
                    branch.Key,
                    branch.Node.Value("buildid"),
                    Trimmed(branch.Node.Value("description")),
                    // When the branch got its build; timeupdated also changes with its description
                    long.TryParse(branch.Node.Value("timebuildupdated") ?? branch.Node.Value("timeupdated"), NumberStyles.None, CultureInfo.InvariantCulture, out var updated)
                        ? DateTimeOffset.FromUnixTimeSeconds(updated)
                        : null,
                    branch.Node.Value("pwdrequired") == "1",
                    WindowsSize(depots, branch.Key)))
                // The current release first, then the newest build; build ids only go up
                .OrderByDescending(branch => branch.IsPublic)
                .ThenByDescending(branch => long.TryParse(branch.BuildId, NumberStyles.None, CultureInfo.InvariantCulture, out var build) ? build : 0)
                .ToList();

            var windows = WindowsDepots(depots)
                .Select(depot => new SteamDepot(
                    depot.Id,
                    Trimmed(depot.Node.Value("name")),
                    (depot.Node.Child("manifests")?.Children() ?? [])
                        .Where(manifest => !string.IsNullOrWhiteSpace(manifest.Node.Value("gid")))
                        .ToDictionary(manifest => manifest.Key, manifest => manifest.Node.Value("gid")!, StringComparer.OrdinalIgnoreCase)))
                .ToList();

            apps.Add(new SteamAppBuilds(id, branches, windows));
        }

        return apps;
    }

    /// <summary>What the app's Windows files come to installed on a branch, if Steam lists their depots.</summary>
    internal static long? WindowsSize(VdfNode? depots, string branch = SteamBranch.Public)
    {
        long total = 0;
        var any = false;

        foreach (var depot in WindowsDepots(depots))
        {
            if (long.TryParse(depot.Node.Child("manifests")?.Child(branch)?.Value("size"), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
            {
                total += size;
                any = true;
            }
        }

        return any ? total : null;
    }

    /// <summary>
    /// The depots a Windows install of the app downloads: for Windows or every platform, in English
    /// or no particular language, leaving out DLC, depots shared from other apps, and the 32-bit
    /// copy of a game that has a 64-bit one.
    /// </summary>
    private static List<(uint Id, VdfNode Node)> WindowsDepots(VdfNode? depots)
    {
        if (depots is null)
            return [];

        var candidates = depots.Children()
            .Select(depot => (Id: uint.TryParse(depot.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0, depot.Node))
            .Where(depot => depot.Id != 0)
            .Where(depot => depot.Node.Value("dlcappid") is null
                            && depot.Node.Value("depotfromapp") is null
                            && depot.Node.Value("sharedinstall") != "1")
            .Where(depot =>
            {
                var config = depot.Node.Child("config");
                var os = config?.Value("oslist");
                var language = config?.Value("language");

                return (string.IsNullOrWhiteSpace(os) || os.Contains("windows", StringComparison.OrdinalIgnoreCase))
                       && (string.IsNullOrWhiteSpace(language) || string.Equals(language, "english", StringComparison.OrdinalIgnoreCase))
                       && config?.Value("lowviolence") != "1";
            })
            .ToList();

        var has64 = candidates.Any(depot => depot.Node.Path("config", "osarch") == "64");

        return candidates.Where(depot => !(has64 && depot.Node.Path("config", "osarch") == "32")).ToList();
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>Splits output into the text after each header line, by the id the header names.</summary>
    private static IEnumerable<(uint Id, string Text)> Sections(string output, Regex header)
    {
        var matches = header.Matches(output);

        for (var i = 0; i < matches.Count; i++)
        {
            var start = matches[i].Index;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : output.Length;

            if (uint.TryParse(matches[i].Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                yield return (id, output[start..end]);
        }
    }

    /// <summary>Runs commands from a script file, which takes any number of them unlike the command line.</summary>
    private static async Task<(string Output, string? Error)> RunScriptAsync(
        string steamCmdPath,
        string username,
        IEnumerable<string> commands,
        ILogger? logger,
        Action<string>? onLine,
        CancellationToken cancellationToken)
    {
        var script = Path.Combine(Path.GetTempPath(), $"lancommander-steam-{Guid.NewGuid():N}.txt");

        await File.WriteAllLinesAsync(script, commands, cancellationToken);

        try
        {
            return await RunAsync(steamCmdPath, username, ["+runscript", script], logger, onLine, cancellationToken);
        }
        finally
        {
            try
            {
                File.Delete(script);
            }
            catch (IOException)
            {
            }
        }
    }

    private static async Task<(string Output, string? Error)> RunAsync(
        string steamCmdPath,
        string username,
        IReadOnlyList<string> arguments,
        ILogger? logger,
        Action<string>? onLine,
        CancellationToken cancellationToken)
    {
        if (!Username().IsMatch(username))
            throw new ArgumentException("Invalid username", nameof(username));

        if (string.IsNullOrWhiteSpace(steamCmdPath) || !File.Exists(steamCmdPath))
            throw new SteamLibraryReadException("SteamCMD could not be found. Install it, or set its path, under Steam on the Accounts tab.");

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

        start.ArgumentList.Add("+login");
        start.ArgumentList.Add(username);

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        start.ArgumentList.Add("+quit");

        // One session signed in as an account at a time; see SteamCmdAccountLock
        using var account = await SteamCmdAccountLock.AcquireAsync(username, cancellationToken);

        SteamCmdEnvironment.Apply(start, username);

        using var process = new Process { StartInfo = start };

        var output = new StringBuilder();
        string? error = null;

        void OnLine(string line)
        {
            lock (output)
            {
                output.Append(line).Append('\n');

                if (SteamAppDownloader.Failure(line) is { } failure)
                    error ??= failure;
            }

            onLine?.Invoke(line);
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
            }

            throw;
        }

        logger?.LogDebug("SteamCMD read {Arguments} for {Username} and exited with {ExitCode}", string.Join(' ', arguments), username, process.ExitCode);

        if (username != "anonymous" && error is not null && error.Contains("not signed in", StringComparison.OrdinalIgnoreCase))
        {
            logger?.LogWarning(
                "SteamCMD could not sign in as {Username} with its saved sign-in (exit code {ExitCode}); HOME is {Home}\n{Output}",
                username,
                process.ExitCode,
                SteamCmdEnvironment.Describe(username),
                SteamCmdSignIn.Tail(output.ToString()));

            throw new SteamLibraryReadException(SteamCmdEnvironment.OwnershipProblem(steamCmdPath) is { } ownership
                ? $"SteamCMD could not sign in as {username}: {ownership}"
                : $"SteamCMD could not sign in as {username}: {error}");
        }

        return (output.ToString(), error);
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_]+$")]
    private static partial Regex Username();

    [GeneratedRegex(@"^License packageID (\d+):")]
    private static partial Regex LicenseHeader();

    [GeneratedRegex(@"^AppID : (\d+), change number : (\d+)", RegexOptions.Multiline)]
    private static partial Regex AppHeader();

    [GeneratedRegex(@"^PackageID : (\d+)", RegexOptions.Multiline)]
    private static partial Regex PackageHeader();
}
