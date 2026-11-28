using System.Text.Json.Serialization;

namespace LANCommander.Plugins.Steam.Api;

/// <summary>A game a Steam account owns, as the library lists it.</summary>
/// <param name="AppId">Steam's id for the game.</param>
/// <param name="Name">The game's name on Steam.</param>
/// <param name="Username">The SteamCMD profile whose account owns it.</param>
/// <param name="IconUrl">The game's small icon, if Steam has one.</param>
/// <param name="Size">How much space the game's Windows files take installed, if Steam says.</param>
public sealed record SteamOwnedGame(uint AppId, string Name, string Username, string? IconUrl, long? Size)
{
    /// <summary>The store's wide header image, used as a thumbnail.</summary>
    public string HeaderUrl => $"https://shared.steamstatic.com/store_item_assets/steam/apps/{AppId}/header.jpg";
}

// store.steampowered.com/api/appdetails
internal sealed class SteamAppDetailsEntry
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("data")]
    public SteamAppDetails? Data { get; set; }
}

/// <summary>What the Steam store says about a game.</summary>
public sealed class SteamAppDetails
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("steam_appid")]
    public uint AppId { get; set; }

    [JsonPropertyName("short_description")]
    public string? ShortDescription { get; set; }

    [JsonPropertyName("developers")]
    public List<string>? Developers { get; set; }

    [JsonPropertyName("publishers")]
    public List<string>? Publishers { get; set; }

    [JsonPropertyName("genres")]
    public List<SteamDescribedItem>? Genres { get; set; }

    [JsonPropertyName("categories")]
    public List<SteamCategory>? Categories { get; set; }

    [JsonPropertyName("release_date")]
    public SteamReleaseDate? ReleaseDate { get; set; }

    [JsonPropertyName("platforms")]
    public SteamPlatforms? Platforms { get; set; }

    [JsonPropertyName("header_image")]
    public string? HeaderImage { get; set; }

    [JsonPropertyName("screenshots")]
    public List<SteamStoreScreenshot>? Screenshots { get; set; }

    [JsonPropertyName("movies")]
    public List<SteamStoreMovie>? Movies { get; set; }
}

public sealed class SteamStoreScreenshot
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("path_thumbnail")]
    public string? Thumbnail { get; set; }

    [JsonPropertyName("path_full")]
    public string? Full { get; set; }
}

/// <summary>
/// A trailer. Older ones list MP4 files; newer ones only DASH and HLS streams, which the importer
/// cannot keep, so it falls back to the MP4 files Steam still serves by the trailer's id.
/// </summary>
public sealed class SteamStoreMovie
{
    [JsonPropertyName("id")]
    public long Id { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("thumbnail")]
    public string? Thumbnail { get; set; }

    [JsonPropertyName("mp4")]
    public SteamStoreMovieFiles? Mp4 { get; set; }

    [JsonPropertyName("highlight")]
    public bool Highlight { get; set; }
}

public sealed class SteamStoreMovieFiles
{
    [JsonPropertyName("480")]
    public string? Low { get; set; }

    [JsonPropertyName("max")]
    public string? Max { get; set; }
}

public sealed class SteamDescribedItem
{
    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

public sealed class SteamCategory
{
    /// <summary>Steam's category id; 2 is single-player.</summary>
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }
}

public sealed class SteamReleaseDate
{
    [JsonPropertyName("coming_soon")]
    public bool ComingSoon { get; set; }

    /// <summary>As the store shows it, e.g. <c>21 Aug, 2012</c>.</summary>
    [JsonPropertyName("date")]
    public string? Date { get; set; }
}

public sealed class SteamPlatforms
{
    [JsonPropertyName("windows")]
    public bool Windows { get; set; }

    [JsonPropertyName("mac")]
    public bool Mac { get; set; }

    [JsonPropertyName("linux")]
    public bool Linux { get; set; }
}
