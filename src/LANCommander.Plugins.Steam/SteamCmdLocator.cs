using System.Formats.Tar;
using System.IO.Compression;
using LANCommander.Plugins.Steam.Storage;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Steam;

/// <summary>
/// Finds SteamCMD, or installs it into the plugin's data folder, so nobody has to type its path.
/// </summary>
/// <remarks>
/// A path saved in the settings is used while it exists. Otherwise SteamCMD is looked for where its
/// installers put it (winget, Scoop, Chocolatey, the Linux packages and Docker image) and on the
/// PATH, and the first found is saved.
/// </remarks>
public sealed class SteamCmdLocator(
    SteamSettingsStore settings,
    SteamPluginPaths paths,
    IHttpClientFactory http,
    ILogger<SteamCmdLocator> logger)
{
    private const string WindowsDownload = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip";
    private const string LinuxDownload = "https://steamcdn-a.akamaihd.net/client/installer/steamcmd_linux.tar.gz";

    private readonly SemaphoreSlim _installing = new(1, 1);

    /// <summary>Whether to look beyond the plugin's own install, which tests turn off.</summary>
    internal bool SearchSystem { get; init; } = true;

    /// <summary>
    /// The SteamCMD the plugin uses, or null when there is none. With no path saved, SteamCMD is
    /// looked for and the one found is saved; a saved path is kept even while nothing is there.
    /// </summary>
    public string? Find()
    {
        var configured = settings.Current.SteamCmdPath;

        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? configured : null;

        var found = Candidates().FirstOrDefault(File.Exists);

        if (found is null)
            return null;

        found = Path.GetFullPath(found);

        logger.LogInformation("Found SteamCMD at {Path}", found);

        settings.Save(settings.Current with { SteamCmdPath = found });

        return found;
    }

    /// <summary>Whether SteamCMD can be installed here: Windows and Linux, where Valve publishes it.</summary>
    public static bool CanInstall => OperatingSystem.IsWindows() || OperatingSystem.IsLinux();

    /// <summary>
    /// Downloads SteamCMD into the plugin's data folder and runs it once so it updates itself, then
    /// saves its path.
    /// </summary>
    /// <param name="status">Receives what is happening, for the page to show.</param>
    public async Task<string> InstallAsync(IProgress<string>? status = null, CancellationToken cancellationToken = default)
    {
        if (!CanInstall)
            throw new PlatformNotSupportedException("Valve publishes SteamCMD for Windows and Linux only.");

        await _installing.WaitAsync(cancellationToken);

        try
        {
            var directory = paths.SteamCmd;
            var executable = InstalledExecutable(directory);

            Directory.CreateDirectory(directory);

            if (!File.Exists(executable))
            {
                status?.Report("Downloading SteamCMD");

                using var client = http.CreateClient(nameof(SteamCmdLocator));
                await using var download = await client.GetStreamAsync(OperatingSystem.IsWindows() ? WindowsDownload : LinuxDownload, cancellationToken);

                if (OperatingSystem.IsWindows())
                {
                    using var buffer = new MemoryStream();

                    await download.CopyToAsync(buffer, cancellationToken);

                    buffer.Position = 0;

                    ZipFile.ExtractToDirectory(buffer, directory, overwriteFiles: true);
                }
                else
                {
                    await using var gzip = new GZipStream(download, CompressionMode.Decompress);

                    await TarFile.ExtractToDirectoryAsync(gzip, directory, overwriteFiles: true, cancellationToken);
                }
            }

            // The download is a bootstrapper that fetches the rest of SteamCMD on its first run
            status?.Report("Updating SteamCMD; this takes a minute or two the first time");

            await LANCommander.Steam.Services.SteamCmdLibraryReader.RunAnonymousAsync(executable, cancellationToken);

            settings.Save(settings.Current with { SteamCmdPath = executable });

            logger.LogInformation("Installed SteamCMD at {Path}", executable);

            return executable;
        }
        finally
        {
            _installing.Release();
        }
    }

    /// <summary>Where SteamCMD's own install leaves it, and where the usual installers do.</summary>
    internal IEnumerable<string> Candidates()
    {
        yield return InstalledExecutable(paths.SteamCmd);

        if (!SearchSystem)
            yield break;

        var name = OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd";

        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

            // winget links its command onto the PATH, but a service may not have that PATH
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links", name);

            var packages = Path.Combine(local, "Microsoft", "WinGet", "Packages");

            if (Directory.Exists(packages))
                foreach (var package in SafeDirectories(packages, "Valve.SteamCMD_*"))
                    yield return Path.Combine(package, name);

            yield return Path.Combine(home, "scoop", "apps", "steamcmd", "current", name);
            yield return Path.Combine(programData, "chocolatey", "bin", name);
            yield return @"C:\steamcmd\steamcmd.exe";
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SteamCMD", name);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "SteamCMD", name);
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", name);
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            yield return "/app/Data/Steam/steamcmd.sh";
            yield return "/usr/games/steamcmd";
            yield return "/usr/local/bin/steamcmd";
            yield return "/usr/bin/steamcmd";
            yield return "/opt/homebrew/bin/steamcmd";
            yield return "/home/steam/steamcmd/steamcmd.sh";
            yield return "/opt/steamcmd/steamcmd.sh";
            yield return Path.Combine(home, "steamcmd", "steamcmd.sh");
            yield return Path.Combine(home, ".steam", "steamcmd", "steamcmd.sh");
        }

        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate;

            try
            {
                candidate = Path.Combine(directory, name);
            }
            catch (ArgumentException)
            {
                continue;
            }

            yield return candidate;
        }
    }

    private static string InstalledExecutable(string directory)
        => Path.Combine(directory, OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd.sh");

    private static IEnumerable<string> SafeDirectories(string path, string pattern)
    {
        try
        {
            return Directory.GetDirectories(path, pattern);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
