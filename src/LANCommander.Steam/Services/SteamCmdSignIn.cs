using System;
using System.Collections.Generic;
using System.Linq;
using LANCommander.Steam.Enums;

namespace LANCommander.Steam.Services;

/// <summary>How signing in to Steam went, with SteamCMD's reason when it did not.</summary>
/// <param name="Status">The outcome.</param>
/// <param name="Message">Why it failed, fit to show the administrator; null on success.</param>
public sealed record SteamCmdSignInResult(SteamCmdStatus Status, string? Message = null)
{
    public bool Succeeded => Status == SteamCmdStatus.Success;
}

/// <summary>
/// Reads whether a SteamCMD session signed in from what it printed. Its exit code is no guide: it
/// can exit with 0 after a sign-in Steam turned down or never finished.
/// </summary>
public static class SteamCmdSignIn
{
    /// <summary>
    /// Printed once Steam has accepted the sign-in, for an account or anonymously, and followed by
    /// <c>OK</c>. On Linux, warnings can land between the two, so they are looked for apart.
    /// </summary>
    private const string SignedIn = "Waiting for user info...";

    /// <param name="output">Everything SteamCMD printed, standard output and error alike.</param>
    public static SteamCmdSignInResult Read(string output)
    {
        bool Has(string text) => output.Contains(text, StringComparison.OrdinalIgnoreCase);

        // Signed in in the end, whatever SteamCMD tried first
        if (SignedInAt(output))
            return new(SteamCmdStatus.Success);

        // With no saved sign-in, SteamCMD tries an empty password, which Steam calls invalid
        if (Has("Cached credentials not found") || Has("password:"))
            return new(SteamCmdStatus.InvalidPassword, "SteamCMD has no saved sign-in for the account. Sign in with its password.");

        if (Has("Invalid Password"))
            return new(SteamCmdStatus.InvalidPassword, "Steam turned down the username or password.");

        if (Has("Two-factor code mismatch") || Has("Invalid Login Auth Code"))
            return new(SteamCmdStatus.SteamGuardRequired, "Steam turned down the Steam Guard code. Enter a new one from the Steam mobile app.");

        if (Has("Two-factor code:"))
            return new(SteamCmdStatus.SteamGuardRequired, "Steam asks for a Steam Guard code. Enter the one the Steam mobile app shows, or confirm the sign-in in the app.");

        if (Has("Steam Guard code:") || Has("Account Logon Denied") || Has("authenticated for your account using Steam Guard"))
            return new(SteamCmdStatus.SteamGuardRequired, "Steam emailed a Steam Guard code. Enter it to finish signing in.");

        if (Has("Rate Limit Exceeded"))
            return new(SteamCmdStatus.Error, "Steam has had too many sign-in attempts from this server. Wait a while and try again.");

        if (Has("confirm the login in the Steam Mobile app"))
            return new(SteamCmdStatus.SteamGuardRequired, "The sign-in wasn't confirmed in the Steam mobile app in time. Try again, or enter the Steam Guard code the app shows.");

        var failure = Lines(output).LastOrDefault(line => line.Contains("FAILED", StringComparison.Ordinal) || line.Contains("ERROR", StringComparison.Ordinal));

        return new(SteamCmdStatus.Error, failure is not null
            ? $"SteamCMD could not sign in: {failure}"
            : "SteamCMD did not sign in. Check the server log for its output.");
    }

    /// <summary>
    /// The last lines SteamCMD printed, for the log when a sign-in fails, with
    /// <paramref name="secrets"/> blanked out.
    /// </summary>
    public static string Tail(string output, int count = 15, params string?[] secrets)
    {
        var tail = string.Join(Environment.NewLine, Lines(output).TakeLast(count));

        foreach (var secret in secrets)
            if (!string.IsNullOrEmpty(secret))
                tail = tail.Replace(secret, "********", StringComparison.Ordinal);

        return tail;
    }

    /// <summary>Whether Steam got as far as the user info, and SteamCMD said OK after it rather than FAILED.</summary>
    private static bool SignedInAt(string output)
    {
        var at = output.IndexOf(SignedIn, StringComparison.OrdinalIgnoreCase);

        if (at < 0)
            return false;

        var after = output[(at + SignedIn.Length)..];
        var ok = after.IndexOf("OK", StringComparison.Ordinal);
        var failed = after.IndexOf("FAILED", StringComparison.Ordinal);

        return ok >= 0 && (failed < 0 || ok < failed);
    }

    private static IEnumerable<string> Lines(string output)
        => output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
