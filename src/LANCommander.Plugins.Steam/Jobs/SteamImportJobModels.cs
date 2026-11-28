using System.Text.Json.Serialization;

namespace LANCommander.Plugins.Steam.Jobs;

/// <summary>Where an import has got to.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SteamImportStage>))]
public enum SteamImportStage
{
    Queued,
    Resolving,
    Downloading,
    Packaging,
    Importing,
    Completed,
    Failed,
    Cancelled,
}

public static class SteamImportStageExtensions
{
    /// <summary>True once an import has stopped, for whatever reason.</summary>
    public static bool IsFinished(this SteamImportStage stage)
        => stage is SteamImportStage.Completed or SteamImportStage.Failed or SteamImportStage.Cancelled;

    /// <summary>True while an import is waiting or running.</summary>
    public static bool IsActive(this SteamImportStage stage) => !stage.IsFinished();
}

/// <summary>
/// Which build of a game to import: the current release, a branch, or each depot at an exact
/// manifest.
/// </summary>
public sealed record SteamBuildChoice
{
    /// <summary>The branch to download, or null for the current release.</summary>
    public string? Branch { get; init; }

    /// <summary>The branch's password, when it has one.</summary>
    public string? BranchPassword { get; init; }

    /// <summary>
    /// Depots to download at these manifests, by depot, instead of a branch: how a build no branch
    /// points at any more is imported.
    /// </summary>
    public Dictionary<uint, ulong>? Manifests { get; init; }

    /// <summary>The build id Steam gives the branch, or the version to call a build pinned by manifests.</summary>
    public string? Version { get; init; }

    /// <summary>The current release, which is what an import gets unless told otherwise.</summary>
    public static SteamBuildChoice Latest { get; } = new();

    [JsonIgnore]
    public bool IsPinned => Manifests is { Count: > 0 };

    [JsonIgnore]
    public bool IsLatest => !IsPinned && (string.IsNullOrWhiteSpace(Branch) || string.Equals(Branch, LANCommander.Steam.Services.SteamBranch.Public, StringComparison.OrdinalIgnoreCase));

    /// <summary>The branch to give SteamCMD, null for the current release.</summary>
    [JsonIgnore]
    public string? SteamBranch => IsLatest || IsPinned ? null : Branch;

    /// <summary>A short description, e.g. <c>previous_version</c> or <c>Build 1.5.4 (manifests)</c>.</summary>
    public string Describe()
        => IsPinned
            ? $"{Version ?? "Custom"} (manifests)"
            : IsLatest
                ? "Latest"
                : Branch!;
}

/// <summary>What an administrator asked to import.</summary>
/// <param name="AppId">Steam's id for the game.</param>
/// <param name="Title">The game's name in the Steam library.</param>
/// <param name="Username">The SteamCMD profile whose account owns the game and downloads it.</param>
/// <param name="StorageLocationId">Archive storage location to import into, or the default.</param>
/// <param name="IncludePackageScript">
/// Give the game a package script, so the server can update it from Steam later.
/// </param>
/// <param name="IconUrl">The game's icon, as the library lists it.</param>
/// <param name="Build">Which build to import; the current release when null.</param>
public sealed record SteamImportRequest(
    uint AppId,
    string Title,
    string Username,
    Guid? StorageLocationId,
    bool IncludePackageScript,
    string? IconUrl = null,
    SteamBuildChoice? Build = null);

/// <summary>An import as it stands at one moment.</summary>
public sealed record SteamImportJobSnapshot
{
    public Guid Id { get; init; }
    public uint AppId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public Guid? StorageLocationId { get; init; }
    public bool IncludePackageScript { get; init; }
    public string? IconUrl { get; init; }

    /// <summary>Which build to import; the current release when null.</summary>
    public SteamBuildChoice? Build { get; init; }

    public SteamImportStage Stage { get; init; }

    /// <summary>Progress through the current stage between 0 and 1, or null when it cannot be told.</summary>
    public double? Progress { get; init; }

    public long BytesCompleted { get; init; }
    public long BytesTotal { get; init; }

    /// <summary>Download speed, while downloading.</summary>
    public double? BytesPerSecond { get; init; }

    /// <summary>What the current stage is doing, for display.</summary>
    public string? Message { get; init; }

    public List<string> Warnings { get; init; } = [];
    public string? Error { get; init; }

    /// <summary>The Steam build downloaded, once known.</summary>
    public string? BuildId { get; init; }

    /// <summary>The game imported, once complete.</summary>
    public Guid? GameId { get; init; }

    public DateTimeOffset CreatedOn { get; init; }
    public DateTimeOffset? StartedOn { get; init; }
    public DateTimeOffset? CompletedOn { get; init; }

    /// <summary>True when this and <paramref name="other"/> import the same game.</summary>
    public bool Duplicates(SteamImportJobSnapshot other) => AppId == other.AppId;
}

/// <summary>What a finished import produced.</summary>
public sealed record SteamImportOutcome(Guid GameId, string? Version, IReadOnlyList<string> Warnings);

/// <summary>Raised when an import cannot go ahead, with a message fit to show the administrator.</summary>
public sealed class SteamImportException(string message, Exception? inner = null) : Exception(message, inner);

public static class SteamImportJobServiceExtensions
{
    /// <summary>
    /// Queues an import of each game, skipping any already queued or importing.
    /// </summary>
    /// <returns>How many were queued, and the titles of those skipped.</returns>
    public static (int Queued, IReadOnlyList<string> Skipped) EnqueueAll(
        this SteamImportJobService jobs,
        IEnumerable<Api.SteamOwnedGame> games,
        Guid? storageLocationId,
        bool includePackageScript,
        IReadOnlyDictionary<uint, SteamBuildChoice>? builds = null)
    {
        var queued = 0;
        var skipped = new List<string>();

        foreach (var game in games)
        {
            try
            {
                jobs.Enqueue(new SteamImportRequest(
                    game.AppId,
                    game.Name,
                    game.Username,
                    storageLocationId is { } id && id != Guid.Empty ? id : null,
                    includePackageScript,
                    game.IconUrl,
                    builds?.GetValueOrDefault(game.AppId) is { IsLatest: false } build ? build : null));

                queued++;
            }
            catch (InvalidOperationException)
            {
                skipped.Add(game.Name);
            }
        }

        return (queued, skipped);
    }
}
