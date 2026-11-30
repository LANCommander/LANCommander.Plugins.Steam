using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace LANCommander.Steam.Services;

/// <summary>
/// The home directory each SteamCMD session runs with: one per account, so an account's sessions
/// share its saved sign-in and no other session can overwrite it.
/// </summary>
/// <remarks>
/// <para>
/// On Linux, SteamCMD keeps its saved sign-ins, logs and caches in <c>$HOME/Steam</c>, not beside
/// itself as on Windows. Sessions started with different homes don't see each other's sign-ins, and
/// a home outside a container's volumes is lost when the container is replaced.
/// </para>
/// <para>
/// Each session also writes the whole of <c>config.vdf</c> back as it quits, as it read it when it
/// started. A session that started before a sign-in and quit after it would put back the file without
/// the sign-in. Giving each account its own home, where <see cref="SteamCmdAccountLock"/> lets one
/// session run at a time, means no session ever overlaps one that is signing in. Anonymous sessions,
/// which keep no sign-in, share a home of their own.
/// </para>
/// <para>
/// Windows ignores <see cref="Home"/>: SteamCMD keeps everything beside itself there.
/// </para>
/// </remarks>
public static class SteamCmdEnvironment
{
    private const string Anonymous = "anonymous";

    /// <summary>The folder the homes are kept in, or null to leave the server's own home.</summary>
    public static string? Home { get; set; }

    /// <summary>The home a session signed in as the account runs with, or null when there is none.</summary>
    public static string? HomeFor(string? username)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(Home))
            return null;

        var account = string.IsNullOrWhiteSpace(username) ? Anonymous : username.Trim().ToLowerInvariant();

        // Usernames are letters, digits and underscores; anything else stays out of the path
        if (account.Any(character => !char.IsAsciiLetterOrDigit(character) && character != '_'))
            account = Anonymous;

        return Path.Combine(Home, account);
    }

    /// <summary>Gives a SteamCMD process the home of the account it signs in as.</summary>
    public static void Apply(ProcessStartInfo start, string? username)
    {
        if (HomeFor(username) is not { } home)
            return;

        Directory.CreateDirectory(home);

        start.Environment["HOME"] = home;
    }

    /// <summary>The home a session for the account runs with, for the log.</summary>
    public static string Describe(string? username)
        => HomeFor(username) ?? Environment.GetEnvironmentVariable("HOME") ?? "(not set)";

    /// <summary>
    /// Why SteamCMD would save nothing, sign-ins included, or null when nothing is in the way.
    /// </summary>
    /// <remarks>
    /// SteamCMD run as root saves nothing at all, though it signs in and exits as normal, when its
    /// folder belongs to another user. That is how a Docker volume owned by the host's user comes out.
    /// </remarks>
    public static string? OwnershipProblem(string steamCmdPath)
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrWhiteSpace(steamCmdPath) || !File.Exists(steamCmdPath))
            return null;

        try
        {
            // The user the server runs as, which every SteamCMD it starts runs as too
            if (!string.Equals(Environment.UserName, "root", StringComparison.Ordinal))
                return null;

            var file = new FileInfo(steamCmdPath);
            var target = file.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? file.FullName;
            var folder = Path.GetDirectoryName(target)!;

            if (OwnerOf(folder) is not { } owner || owner == 0)
                return null;

            return $"SteamCMD's folder {folder} belongs to user {owner}, but the server runs SteamCMD as root, and SteamCMD then saves nothing, so no sign-in is kept. "
                + $"Give the folder to root, for example with: chown -R root:root \"{folder}\"";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static uint? OwnerOf(string path)
    {
        var start = new ProcessStartInfo("stat")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("%u");
        start.ArgumentList.Add(path);

        using var process = Process.Start(start);

        if (process is null)
            return null;

        var output = process.StandardOutput.ReadToEnd();

        process.WaitForExit(5000);

        return uint.TryParse(output.Trim(), out var owner) ? owner : null;
    }

    /// <summary>Every <c>config.vdf</c> SteamCMD may keep saved sign-ins in.</summary>
    public static IEnumerable<string> ConfigFiles(string steamCmdPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (!string.IsNullOrWhiteSpace(Home))
            {
                if (Directory.Exists(Home))
                    foreach (var home in Directory.EnumerateDirectories(Home))
                        yield return Path.Combine(home, "Steam", "config", "config.vdf");
            }
            else if (Environment.GetEnvironmentVariable("HOME") is { Length: > 0 } home)
            {
                yield return Path.Combine(home, "Steam", "config", "config.vdf");
            }
        }

        yield return Path.Combine(Path.GetDirectoryName(Path.GetFullPath(steamCmdPath))!, "config", "config.vdf");
    }
}
