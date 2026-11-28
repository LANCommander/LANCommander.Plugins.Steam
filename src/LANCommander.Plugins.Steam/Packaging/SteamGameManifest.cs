using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using LANCommander.Plugins.Steam.Api;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using LANCommander.Steam.Models.SteamCmdNet;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Plugins.Steam.Packaging;

/// <summary>What the manifest of an imported game is built from.</summary>
/// <param name="AppId">Steam's id for the game.</param>
/// <param name="Title">The name to use when the store has none.</param>
/// <param name="BuildId">The Steam build being imported, which becomes the game's version.</param>
/// <param name="GameId">The game to update, or null to add one.</param>
/// <param name="Details">What the store says about the game, if it has a page.</param>
/// <param name="AppInfo">The game's app info, for its launch options, if it could be read.</param>
/// <param name="Redistributables">Redistributables already on the server to link the game to.</param>
public sealed record SteamManifestSource(
    uint AppId,
    string Title,
    string BuildId,
    Guid? GameId,
    SteamAppDetails? Details,
    AppInfo? AppInfo,
    IReadOnlyList<(Guid Id, string Name)> Redistributables);

/// <summary>Builds the game manifest an imported Steam game's package carries.</summary>
public static partial class SteamGameManifest
{
    /// <summary>The provider recorded against the Steam app id.</summary>
    public const string ExternalIdProvider = "Steam";

    /// <summary>The custom field the Steam app id is recorded in, which the package script reads.</summary>
    public const string AppIdField = "AppId";

    /// <summary>Steam's category id for single-player games.</summary>
    private const int SinglePlayerCategory = 2;

    public static Sdk.Game Build(SteamManifestSource source)
    {
        var details = source.Details;
        var title = Clean(details?.Name) ?? source.Title;
        var appId = source.AppId.ToString(CultureInfo.InvariantCulture);

        var game = new Sdk.Game
        {
            Id = source.GameId ?? Guid.NewGuid(),
            ManifestVersion = VersionHelper.GetCurrentVersion().ToString(),
            Title = title,
            SortTitle = ToSortTitle(title),
            Version = source.BuildId,
            DirectoryName = DirectoryName(source.AppInfo?.Config?.InstallDirectory, title),
            Description = Clean(details?.ShortDescription) ?? string.Empty,
            Notes = $"Imported from Steam app {appId} by the LANCommander Steam plugin.",
            ReleasedOn = ReleaseDate(details?.ReleaseDate) ?? default,
            Singleplayer = details?.Categories?.Any(category => category.Id == SinglePlayerCategory) ?? false,
            Type = GameType.MainGame,
        };

        foreach (var developer in Names(details?.Developers))
            game.Developers.Add(new Sdk.Company { Name = developer });

        foreach (var publisher in Names(details?.Publishers))
            game.Publishers.Add(new Sdk.Company { Name = publisher });

        foreach (var genre in Names(details?.Genres?.Select(genre => genre.Description)))
            game.Genres.Add(new Sdk.Genre { Name = genre });

        // SteamCMD is told to download the Windows depots
        game.Platforms.Add(new Sdk.Platform { Name = "Windows" });

        game.ExternalIds.Add(new Sdk.GameExternalId { Provider = ExternalIdProvider, ExternalId = appId });
        game.CustomFields.Add(new Sdk.GameCustomField(AppIdField, appId));

        foreach (var action in Actions(source.AppInfo, title))
            game.Actions.Add(action);

        foreach (var (id, name) in source.Redistributables)
            game.Redistributables.Add(new Sdk.Redistributable { Id = id, Name = name });

        return game;
    }

    /// <summary>
    /// Play actions from the game's Steam launch options: those for Windows, or for any system, that
    /// are not hidden behind a beta branch or a DLC.
    /// </summary>
    public static IReadOnlyList<Sdk.Action> Actions(AppInfo? appInfo, string title)
    {
        var actions = new List<Sdk.Action>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var entries = (appInfo?.Config?.Launch ?? [])
            .OrderBy(entry => int.TryParse(entry.Key, NumberStyles.None, CultureInfo.InvariantCulture, out var order) ? order : int.MaxValue)
            .Select(entry => entry.Value)
            .Where(entry => !string.IsNullOrWhiteSpace(entry.Executable))
            .Where(entry => entry.Config?.OperatingSystemList is not { Length: > 0 } systems
                            || systems.Contains("windows", StringComparison.OrdinalIgnoreCase))
            .Where(entry => string.IsNullOrWhiteSpace(entry.Config?.BetaKey) && string.IsNullOrWhiteSpace(entry.Config?.OwnsDlc))
            // Steam's "none" and "default" launch straight into the game; the rest are extras such
            // as a server, an editor or a manual
            .OrderBy(entry => entry.Type is null or "default" or "none" ? 0 : 1);

        foreach (var entry in entries)
        {
            var name = Clean(entry.Description) ?? (actions.Count == 0 ? title : Path.GetFileNameWithoutExtension(entry.Executable!));

            // The importer looks actions up by name, so two of the same name would be one action
            if (!names.Add(name))
                continue;

            var path = entry.Executable!.Replace('/', '\\').TrimStart('\\');

            actions.Add(new Sdk.Action
            {
                Name = name,
                Path = path,
                Arguments = entry.Arguments ?? string.Empty,
                WorkingDirectory = WorkingDirectory(path),
                Type = actions.Count == 0 ? ActionType.Primary : ActionType.Secondary,
                SortOrder = actions.Count,
                Platforms = RuntimePlatform.Windows,
            });
        }

        return actions;
    }

    /// <summary>
    /// An id that is the same each time it is asked for with the same parts, so that importing a
    /// game again updates its media and scripts rather than adding more.
    /// </summary>
    public static Guid StableId(params object[] parts)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', parts.Select(part => Convert.ToString(part, CultureInfo.InvariantCulture)))));

        return new Guid(bytes.AsSpan(0, 16));
    }

    /// <summary>Moves a leading article to the end, so titles sort where a reader expects.</summary>
    public static string ToSortTitle(string title)
    {
        foreach (var article in (string[])["The ", "A ", "An "])
            if (title.StartsWith(article, StringComparison.OrdinalIgnoreCase) && title.Length > article.Length)
                return $"{title[article.Length..]}, {title[..(article.Length - 1)]}";

        return title;
    }

    /// <summary>Reads the store's release date, which it writes for people (<c>21 Aug, 2012</c>).</summary>
    internal static DateTime? ReleaseDate(SteamReleaseDate? date)
    {
        if (date is null || date.ComingSoon || string.IsNullOrWhiteSpace(date.Date))
            return null;

        string[] formats = ["d MMM, yyyy", "MMM d, yyyy", "d MMM yyyy", "MMM yyyy", "yyyy"];

        return DateTime.TryParseExact(date.Date.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var parsed)
            ? DateTime.SpecifyKind(parsed, DateTimeKind.Utc)
            : null;
    }

    private static string WorkingDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path.Replace('\\', '/'))?.Replace('/', '\\');

        return string.IsNullOrEmpty(directory) ? "{InstallDir}" : $"{{InstallDir}}\\{directory}";
    }

    private static string DirectoryName(string? installDirectory, string title)
    {
        var name = string.IsNullOrWhiteSpace(installDirectory) ? title : installDirectory;
        var invalid = Path.GetInvalidFileNameChars().Concat([':', '*', '?', '"', '<', '>', '|', '/', '\\']).ToHashSet();
        var cleaned = new string(name.Where(character => !invalid.Contains(character)).ToArray()).Trim().TrimEnd('.');

        return cleaned.Length > 0 ? cleaned : "Game";
    }

    private static IEnumerable<string> Names(IEnumerable<string?>? names)
        => (names ?? []).Select(Clean).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>The store writes some text as HTML; this keeps the words.</summary>
    private static string? Clean(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var text = WebUtility.HtmlDecode(Tags().Replace(value, " "));
        text = Whitespace().Replace(text, " ").Trim();

        return text.Length > 0 ? text : null;
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
