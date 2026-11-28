using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace LANCommander.Steam.Services;

/// <summary>
/// The home directory every SteamCMD session runs with, so they all share one saved sign-in.
/// </summary>
/// <remarks>
/// <para>
/// On Linux, SteamCMD keeps its saved sign-ins, logs and caches in <c>$HOME/Steam</c>, not beside
/// itself as on Windows. Sessions started with different homes don't see each other's sign-ins, and
/// a home outside a container's volumes is lost when the container is replaced. Giving every
/// session the same home in the plugin's data folder settles both.
/// </para>
/// <para>
/// Windows ignores <see cref="Home"/>: SteamCMD keeps everything beside itself there.
/// </para>
/// </remarks>
public static class SteamCmdEnvironment
{
    /// <summary>The home directory to run SteamCMD with, or null to leave the server's own.</summary>
    public static string? Home { get; set; }

    /// <summary>Gives a SteamCMD process the shared home.</summary>
    public static void Apply(ProcessStartInfo start)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(Home))
            return;

        Directory.CreateDirectory(Home);

        start.Environment["HOME"] = Home;
    }

    /// <summary>Where SteamCMD keeps its saved sign-ins, most likely first.</summary>
    public static IEnumerable<string> ConfigFiles(string steamCmdPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            var home = string.IsNullOrWhiteSpace(Home) ? Environment.GetEnvironmentVariable("HOME") : Home;

            if (!string.IsNullOrWhiteSpace(home))
                yield return Path.Combine(home, "Steam", "config", "config.vdf");
        }

        yield return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(steamCmdPath))!, "config", "config.vdf");
    }
}
