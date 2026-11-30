using System.Globalization;
using System.Net.Http.Json;

namespace LANCommander.Plugins.Steam.Api;

/// <summary>Reads what the Steam store says about a game, and downloads its media.</summary>
public sealed class SteamLibraryClient(HttpClient http)
{
    private const string Store = "https://store.steampowered.com";

    /// <summary>What the store says about an app, or null when the store has no page for it.</summary>
    public async Task<SteamAppDetails?> GetAppDetailsAsync(uint appId, CancellationToken cancellationToken = default)
    {
        // English, and US pricing rules for what is listed, so a server's imports read the same
        // wherever it runs
        var url = $"{Store}/api/appdetails?appids={appId}&l=english&cc=us";

        using var response = await http.GetAsync(url, cancellationToken);

        if (!response.IsSuccessStatusCode)
            return null;

        var entries = await response.Content.ReadFromJsonAsync(SteamJsonContext.Default.DictionaryStringSteamAppDetailsEntry, cancellationToken);

        return entries?.GetValueOrDefault(appId.ToString(CultureInfo.InvariantCulture)) is { Success: true, Data: { } data }
            ? data
            : null;
    }

    /// <summary>
    /// Downloads a file to <paramref name="path"/> when the URL has one of the kind wanted, e.g.
    /// <c>image/</c>, returning its type; null when there is none. The store answers a missing file
    /// with a redirect to a page, which counts as none.
    /// </summary>
    /// <remarks>
    /// A connection that drops part way, as Steam's CDN does now and then with a large trailer, is
    /// tried again a couple of times, then counts as none, so one piece of media can't fail an import.
    /// </remarks>
    public async Task<string?> DownloadAsync(string url, string path, string typePrefix, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

                var type = response.Content.Headers.ContentType?.MediaType;

                if (!response.IsSuccessStatusCode || type?.StartsWith(typePrefix, StringComparison.OrdinalIgnoreCase) != true)
                    return null;

                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

                await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
                await using (var target = File.Create(path))
                    await source.CopyToAsync(target, cancellationToken);

                return type;
            }
            catch (Exception exception) when (IsConnectionFailure(exception, cancellationToken))
            {
                if (File.Exists(path))
                    File.Delete(path);

                if (attempt >= DownloadAttempts)
                    return null;

                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), cancellationToken);
            }
        }
    }

    /// <summary>How many times a download is tried before it counts as missing.</summary>
    private const int DownloadAttempts = 3;

    /// <summary>
    /// Whether the exception is the connection to a website failing, as opposed to anything on the
    /// server's side such as a full disk. A connection reset part way through a response arrives as
    /// an <see cref="IOException"/>, not an <see cref="HttpRequestException"/>.
    /// </summary>
    public static bool IsConnectionFailure(Exception exception, CancellationToken cancellationToken = default)
        => exception is HttpRequestException or HttpIOException
           || exception is IOException { InnerException: System.Net.Sockets.SocketException }
           || (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested);
}
