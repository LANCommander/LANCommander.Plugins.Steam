using System.Globalization;
using LANCommander.Plugins.Steam.Api;
using LANCommander.SDK.Enums;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Plugins.Steam.Packaging;

/// <summary>Fetches a game's trailers, screenshots and artwork from the Steam store, to carry in its package.</summary>
public sealed class SteamArtwork(SteamLibraryClient client)
{
    private const string Assets = "https://shared.steamstatic.com/store_item_assets/steam/apps";

    /// <summary>The longest name the server keeps for a piece of media.</summary>
    private const int NameLength = 64;

    /// <summary>The store image each kind of artwork is taken from, best first.</summary>
    internal static IReadOnlyList<(MediaType Type, string[] Files)> Sources { get; } =
    [
        (MediaType.Cover, ["library_600x900_2x.jpg", "library_600x900.jpg"]),
        (MediaType.Background, ["library_hero.jpg"]),
        (MediaType.Logo, ["logo.png"]),
        (MediaType.Grid, ["header.jpg"]),
    ];

    /// <summary>
    /// Everything the store has for the game: trailers first, then screenshots, then the artwork.
    /// Media ids follow from the game and the piece of media, so importing the game again replaces
    /// its media rather than adding to it.
    /// </summary>
    /// <param name="gameId">The game the media is for.</param>
    /// <param name="appId">The game's Steam app id.</param>
    /// <param name="details">The store's page for the game, which lists its trailers and screenshots.</param>
    /// <param name="iconUrl">The game's icon, as the library lists it, if it has one.</param>
    /// <param name="directory">Where to download the files to.</param>
    /// <param name="cancellationToken">Cancels the downloads.</param>
    public async Task<IReadOnlyList<LcxMedia>> GetAsync(
        Guid gameId,
        uint appId,
        SteamAppDetails? details,
        string? iconUrl,
        string directory,
        CancellationToken cancellationToken)
    {
        var media = new List<LcxMedia>();

        async Task<bool> AddAsync(MediaType type, string name, string url, string typePrefix, params object[] key)
        {
            var id = SteamGameManifest.StableId([gameId, "media", type, .. key]);
            var path = Path.Combine(directory, id.ToString("N"));

            if (await client.DownloadAsync(url, path, typePrefix, cancellationToken) is not { } mimeType)
                return false;

            media.Add(new LcxMedia(
                new Sdk.Media
                {
                    Id = id,
                    FileId = Guid.NewGuid(),
                    Name = name.Length > NameLength ? name[..NameLength] : name,
                    Type = type,
                    SourceUrl = url,
                    MimeType = mimeType,
                },
                path));

            return true;
        }

        foreach (var movie in details?.Movies ?? [])
        {
            var name = string.IsNullOrWhiteSpace(movie.Name) ? "Trailer" : movie.Name.Trim();

            foreach (var url in VideoSources(movie))
                if (await AddAsync(MediaType.Video, name, url, "video/", movie.Id))
                    break;
        }

        var screenshots = details?.Screenshots ?? [];

        for (var index = 0; index < screenshots.Count; index++)
        {
            if (string.IsNullOrWhiteSpace(screenshots[index].Full))
                continue;

            var url = screenshots[index].Full!;

            // The file name is the screenshot's hash, which outlasts its place in the list
            await AddAsync(MediaType.Screenshot, $"Screenshot {index + 1}", url, "image/", FileName(url));
        }

        var app = appId.ToString(CultureInfo.InvariantCulture);

        foreach (var (type, files) in Sources)
            foreach (var file in files)
                if (await AddAsync(type, type.ToString(), $"{Assets}/{app}/{file}", "image/"))
                    break;

        if (!string.IsNullOrWhiteSpace(iconUrl))
            await AddAsync(MediaType.Icon, nameof(MediaType.Icon), iconUrl, "image/");

        return media;
    }

    /// <summary>
    /// Where a trailer's MP4 might be, best first. The store lists MP4 files only for older
    /// trailers; Steam still serves most others by the trailer's id, but not the newest, which
    /// only exist as streams.
    /// </summary>
    internal static IEnumerable<string> VideoSources(SteamStoreMovie movie)
    {
        if (!string.IsNullOrWhiteSpace(movie.Mp4?.Max))
            yield return movie.Mp4.Max;

        var id = movie.Id.ToString(CultureInfo.InvariantCulture);

        yield return $"{Assets}/{id}/movie_max.mp4";

        if (!string.IsNullOrWhiteSpace(movie.Mp4?.Low))
            yield return movie.Mp4.Low;

        yield return $"{Assets}/{id}/movie480.mp4";
    }

    private static string FileName(string url)
        => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? Path.GetFileName(uri.AbsolutePath) : url;
}
