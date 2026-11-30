using System;
using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace LANCommander.Steam.Services;

/// <summary>
/// Lets one SteamCMD session at a time sign in as each account, across the whole process.
/// </summary>
/// <remarks>
/// Steam refreshes the sign-in SteamCMD keeps for an account each time it is used. Two sessions
/// signing in as the account at once can spoil it, after which SteamCMD asks for the password
/// again. Anonymous sessions keep no sign-in and need no lock.
/// </remarks>
public static partial class SteamCmdAccountLock
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether a session is signed in as the account now.</summary>
    public static bool IsHeld(string? username)
        => !IsAnonymous(username) && Locks.TryGetValue(username!, out var gate) && gate.CurrentCount == 0;

    /// <summary>
    /// Waits until no other session is signed in as the account, and holds it until disposed. An
    /// anonymous or missing username holds nothing.
    /// </summary>
    public static async Task<IDisposable> AcquireAsync(string? username, CancellationToken cancellationToken = default)
    {
        if (IsAnonymous(username))
            return Released.Instance;

        var gate = Locks.GetOrAdd(username!, _ => new SemaphoreSlim(1, 1));

        await gate.WaitAsync(cancellationToken);

        return new Holder(gate);
    }

    /// <summary>
    /// The account a SteamCMD command line signs in or out as, if any: what follows <c>+login</c>
    /// or <c>+logout</c>.
    /// </summary>
    public static string? AccountIn(string arguments)
        => Login().Match(arguments) is { Success: true } match ? match.Groups[1].Value : null;

    private static bool IsAnonymous(string? username)
        => string.IsNullOrWhiteSpace(username) || string.Equals(username, "anonymous", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"\+log(?:in|out)\s+""?([^\s""]+)")]
    private static partial Regex Login();

    private sealed class Holder(SemaphoreSlim gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                gate.Release();
        }
    }

    private sealed class Released : IDisposable
    {
        public static readonly Released Instance = new();

        public void Dispose()
        {
        }
    }
}
