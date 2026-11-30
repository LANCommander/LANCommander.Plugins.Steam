using System.Collections.Concurrent;
using System.Globalization;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.Steam.Abstractions;
using LANCommander.Steam.Services;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Steam.Api;

/// <summary>Where an account's library comes from; SteamCMD, signed in as the account.</summary>
public interface ISteamLibrarySource
{
    /// <exception cref="SteamLibraryReadException">The account could not be read.</exception>
    Task<IReadOnlyList<uint>> GetOwnedAppIdsAsync(string username, CancellationToken cancellationToken);

    Task<IReadOnlyList<SteamAppSummary>> GetAppInfoAsync(
        string username,
        IReadOnlyCollection<uint> appIds,
        IProgress<int>? progress,
        CancellationToken cancellationToken);

    /// <summary>The branches and Windows depots of an app, or null when Steam has no info for it.</summary>
    /// <exception cref="SteamLibraryReadException">SteamCMD could not be run.</exception>
    Task<SteamAppBuilds?> GetBuildsAsync(uint appId, string? username, CancellationToken cancellationToken);
}

/// <summary>Reads libraries with the SteamCMD the plugin finds.</summary>
public sealed class SteamCmdLibrarySource(SteamCmdLocator locator, ILogger<SteamCmdLibrarySource> logger) : ISteamLibrarySource
{
    public Task<IReadOnlyList<uint>> GetOwnedAppIdsAsync(string username, CancellationToken cancellationToken)
        => SteamCmdLibraryReader.GetOwnedAppIdsAsync(Path(), username, logger, cancellationToken);

    public Task<IReadOnlyList<SteamAppSummary>> GetAppInfoAsync(
        string username,
        IReadOnlyCollection<uint> appIds,
        IProgress<int>? progress,
        CancellationToken cancellationToken)
        => SteamCmdLibraryReader.GetAppInfoAsync(Path(), username, appIds, progress, logger: logger, cancellationToken: cancellationToken);

    public Task<SteamAppBuilds?> GetBuildsAsync(uint appId, string? username, CancellationToken cancellationToken)
        => SteamCmdLibraryReader.GetBuildsAsync(Path(), appId, username, logger, cancellationToken);

    private string Path()
        => locator.Find() ?? throw new SteamLibraryReadException("SteamCMD could not be found. Install it, or set its path, under Steam on the Accounts tab.");
}

/// <summary>An account's library as last read: the apps its licenses grant.</summary>
public sealed record SteamAccountLibrary
{
    public string Username { get; init; } = string.Empty;
    public DateTimeOffset ReadOn { get; init; }
    public List<uint> AppIds { get; init; } = [];
}

/// <summary>What SteamCMD said about an app, and when.</summary>
public sealed record SteamCachedApp
{
    public uint AppId { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string? OsList { get; init; }
    public string? IconHash { get; init; }
    public long? Size { get; init; }
    public DateTimeOffset ReadOn { get; init; }

    public bool IsWindowsGame
        => string.Equals(Type, "Game", StringComparison.OrdinalIgnoreCase)
           && (string.IsNullOrWhiteSpace(OsList) || OsList.Contains("windows", StringComparison.OrdinalIgnoreCase));
}

/// <summary>Where reading an account's library has got.</summary>
/// <param name="Username">The account.</param>
/// <param name="ReadOn">When the library was last read in full, if it has been.</param>
/// <param name="Reading">Whether it is being read now.</param>
/// <param name="Done">Apps read so far, while reading app info.</param>
/// <param name="Total">Apps to read, while reading app info.</param>
/// <param name="Error">Why the last read failed, if it did.</param>
/// <param name="Waiting">Waiting for another SteamCMD session signed in as the account, such as a download, to finish.</param>
public sealed record SteamLibraryStatus(string Username, DateTimeOffset? ReadOn, bool Reading, int Done, int Total, string? Error, bool Waiting = false);

/// <summary>
/// The games the signed-in Steam accounts own, read through SteamCMD in the background and kept on
/// disk, so pages show the last read at once.
/// </summary>
/// <remarks>
/// An account's licenses are read again whenever its library is, which is quick. Reading an app's
/// info is slower (around a quarter of a second each), so it is kept for a week, and only new apps
/// and stale ones are read again.
/// </remarks>
public sealed class SteamLibraryService : IDisposable
{
    /// <summary>A library older than this is read again when a page shows it.</summary>
    internal static readonly TimeSpan LibraryLifetime = TimeSpan.FromHours(12);

    /// <summary>An app's info older than this is read again with its library.</summary>
    internal static readonly TimeSpan AppLifetime = TimeSpan.FromDays(7);

    /// <summary>How long an app's builds are kept, for the build picker to open quickly the second time.</summary>
    internal static readonly TimeSpan BuildsLifetime = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<uint, (DateTimeOffset ReadOn, SteamAppBuilds? Builds)> _builds = new();

    private readonly SteamPluginPaths _paths;
    private readonly ISteamCmdProfileStore _profiles;
    private readonly ISteamLibrarySource _source;
    private readonly ILogger<SteamLibraryService> _logger;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _lock = new();

    private readonly ConcurrentDictionary<string, SteamLibraryStatus> _status = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SteamAccountLibrary?> _libraries = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, SteamCachedApp>? _apps;
    private DateTimeOffset _lastProgress;

    public SteamLibraryService(
        SteamPluginPaths paths,
        ISteamCmdProfileStore profiles,
        ISteamLibrarySource source,
        ILogger<SteamLibraryService> logger)
    {
        _paths = paths;
        _profiles = profiles;
        _source = source;
        _logger = logger;
    }

    /// <summary>Raised when a library or its reading changes. May be raised on any thread.</summary>
    public event Action? Changed;

    /// <summary>The signed-in accounts, by username.</summary>
    public async Task<IReadOnlyList<string>> AccountsAsync()
        => (await _profiles.GetAllAsync())
            .Select(profile => profile.Username)
            .Where(username => !string.IsNullOrWhiteSpace(username))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The Windows games one account owns, or every account when <paramref name="username"/> is null,
    /// as last read. A game more than one account owns is listed once, under the first.
    /// </summary>
    public async Task<IReadOnlyList<SteamOwnedGame>> GetGamesAsync(string? username)
    {
        var apps = Apps();
        var games = new List<SteamOwnedGame>();

        foreach (var account in await AccountsFor(username))
        {
            if (Library(account) is not { } library)
                continue;

            foreach (var appId in library.AppIds)
                if (apps.GetValueOrDefault(Key(appId)) is { IsWindowsGame: true } app)
                    games.Add(new SteamOwnedGame(appId, app.Name, account, IconUrl(app), app.Size));
        }

        return games
            .DistinctBy(game => game.AppId)
            .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The builds of an app that can be imported: its branches and Windows depots, read from Steam
    /// unless they were a few minutes ago. Null when Steam has no info for the app.
    /// </summary>
    /// <exception cref="SteamLibraryReadException">SteamCMD could not be run.</exception>
    /// <param name="username">The account that owns the app, which Steam gives info an anonymous session is denied.</param>
    public async Task<SteamAppBuilds?> GetBuildsAsync(uint appId, string? username = null, CancellationToken cancellationToken = default)
    {
        if (_builds.TryGetValue(appId, out var cached) && DateTimeOffset.UtcNow - cached.ReadOn < BuildsLifetime)
            return cached.Builds;

        var builds = await _source.GetBuildsAsync(appId, username, cancellationToken);

        _builds[appId] = (DateTimeOffset.UtcNow, builds);

        return builds;
    }

    /// <summary>Where reading stands for one account, or each when <paramref name="username"/> is null.</summary>
    public async Task<IReadOnlyList<SteamLibraryStatus>> GetStatusAsync(string? username)
        => (await AccountsFor(username)).Select(Status).ToList();

    /// <summary>
    /// Starts reading the libraries of one account or all of them, unless they are being read
    /// already. Without <paramref name="force"/>, a library read recently is left as it is.
    /// </summary>
    public async Task ReadAsync(string? username, bool force)
    {
        foreach (var account in await AccountsFor(username))
        {
            var status = Status(account);

            if (status.Reading)
                continue;

            if (!force && status.Error is null && status.ReadOn is { } read && DateTimeOffset.UtcNow - read < LibraryLifetime)
                continue;

            _status[account] = status with { Reading = true, Done = 0, Total = 0, Error = null };

            Changed?.Invoke();

            _ = Task.Run(() => ReadAccountAsync(account, force, _stopping.Token));
        }
    }

    /// <summary>Reads one account's library; finishes when it has.</summary>
    internal async Task ReadAccountAsync(string username, bool force, CancellationToken cancellationToken)
    {
        try
        {
            // Only one session may be signed in as an account at once, so a download holds up the read
            if (SteamCmdAccountLock.IsHeld(username))
                Update(username, status => status with { Waiting = true });

            var owned = await _source.GetOwnedAppIdsAsync(username, cancellationToken);

            Update(username, status => status with { Waiting = false });
            var apps = Apps();
            var now = DateTimeOffset.UtcNow;
            var lifetime = force ? TimeSpan.FromDays(1) : AppLifetime;

            var stale = owned
                .Where(appId => apps.GetValueOrDefault(Key(appId)) is not { } app || now - app.ReadOn > lifetime)
                .ToList();

            Update(username, status => status with { Done = 0, Total = stale.Count });

            if (stale.Count > 0)
            {
                var progress = new SynchronousProgress<int>(done =>
                {
                    _status.AddOrUpdate(username, _ => Status(username), (_, status) => status with { Done = done });

                    // SteamCMD reads several apps a second; a page needs to hear of a few of them
                    if (DateTimeOffset.UtcNow - _lastProgress > TimeSpan.FromMilliseconds(500))
                    {
                        _lastProgress = DateTimeOffset.UtcNow;
                        Changed?.Invoke();
                    }
                });

                var read = await _source.GetAppInfoAsync(username, stale, progress, cancellationToken);

                SaveApps(read.Select(app => new SteamCachedApp
                {
                    AppId = app.AppId,
                    Name = app.Name,
                    Type = app.Type,
                    OsList = app.OsList,
                    IconHash = app.IconHash,
                    Size = app.Size,
                    ReadOn = now,
                }));
            }

            var library = new SteamAccountLibrary { Username = username, ReadOn = now, AppIds = owned.ToList() };

            JsonFile.Write(LibraryPath(username), library, SteamJsonContext.Default.SteamAccountLibrary);

            _libraries[username] = library;

            Update(username, status => status with { ReadOn = now, Reading = false, Error = null });

            _logger.LogInformation("Read the Steam library of {Username}: {Count} apps, {Read} looked up", username, owned.Count, stale.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Update(username, status => status with { Reading = false, Waiting = false });
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not read the Steam library of {Username}", username);

            Update(username, status => status with
            {
                Reading = false,
                Waiting = false,
                Error = exception is SteamLibraryReadException or ArgumentException
                    ? exception.Message
                    : $"The library of {username} could not be read: {exception.Message}",
            });
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    private void Update(string username, Func<SteamLibraryStatus, SteamLibraryStatus> change)
    {
        _status.AddOrUpdate(username, _ => change(Status(username)), (_, status) => change(status));

        Changed?.Invoke();
    }

    private SteamLibraryStatus Status(string username)
        => _status.GetOrAdd(username, name => new SteamLibraryStatus(name, Library(name)?.ReadOn, false, 0, 0, null));

    private async Task<IReadOnlyList<string>> AccountsFor(string? username)
    {
        var accounts = await AccountsAsync();

        return username is null
            ? accounts
            : accounts.Where(account => string.Equals(account, username, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private SteamAccountLibrary? Library(string username)
        => _libraries.GetOrAdd(username, name =>
        {
            try
            {
                return JsonFile.Read(LibraryPath(name), SteamJsonContext.Default.SteamAccountLibrary);
            }
            catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException)
            {
                _logger.LogWarning(exception, "Could not read the stored Steam library of {Username}; it will be read again", name);

                return null;
            }
        });

    private IReadOnlyDictionary<string, SteamCachedApp> Apps()
    {
        lock (_lock)
        {
            if (_apps is null)
            {
                try
                {
                    _apps = JsonFile.Read(AppsPath, SteamJsonContext.Default.DictionaryStringSteamCachedApp) ?? [];
                }
                catch (Exception exception) when (exception is IOException or System.Text.Json.JsonException)
                {
                    _logger.LogWarning(exception, "Could not read the stored Steam app info; it will be read again");

                    _apps = [];
                }
            }

            return new Dictionary<string, SteamCachedApp>(_apps);
        }
    }

    private void SaveApps(IEnumerable<SteamCachedApp> apps)
    {
        lock (_lock)
        {
            _apps ??= [];

            foreach (var app in apps)
                _apps[Key(app.AppId)] = app;

            JsonFile.Write(AppsPath, _apps, SteamJsonContext.Default.DictionaryStringSteamCachedApp);
        }
    }

    private string AppsPath => Path.Combine(_paths.Library, "apps.json");

    // Steam usernames are letters, digits and underscores; anything else is kept out of the path
    private string LibraryPath(string username)
        => Path.Combine(_paths.Library, $"{new string(username.ToLowerInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c == '_').ToArray())}.json");

    private static string? IconUrl(SteamCachedApp app)
        => string.IsNullOrWhiteSpace(app.IconHash)
            ? null
            : $"https://media.steampowered.com/steamcommunity/public/images/apps/{app.AppId}/{app.IconHash}.jpg";

    private static string Key(uint appId) => appId.ToString(CultureInfo.InvariantCulture);
}
