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
    public async Task<string?> DownloadAsync(string url, string path, string typePrefix, CancellationToken cancellationToken = default)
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
        catch (HttpRequestException)
        {
            if (File.Exists(path))
                File.Delete(path);

            return null;
        }
    }
}
