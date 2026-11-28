using Microsoft.Extensions.Logging.Abstractions;
using LANCommander.Plugins.Steam.Storage;
using System.Net;
using System.Text;
using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Plugins.Steam.Tests;

/// <summary>Answers HTTP requests from a function, so tests never reach Steam.</summary>
public sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<Uri> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        lock (Requests)
            Requests.Add(request.RequestUri!);

        return Task.FromResult(respond(request));
    }

    public static HttpResponseMessage Json(string json)
        => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static HttpResponseMessage Image(string type = "image/jpeg")
        => new(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new(type) } } };

    public static HttpResponseMessage NotFound() => new(HttpStatusCode.NotFound) { Content = new StringContent("") };
}

/// <summary>The server's providers, standing in for the host in tests.</summary>
public static class FakeHost
{
    public static void AddProviders(IServiceCollection services)
    {
        services.AddScoped<IPackageImporter, RecordingImporter>();
        services.AddScoped<IRedistributableProvider>(_ => new FixedRedistributables([]));
        services.AddScoped<IGameProvider, FakeGames>();
    }

    /// <summary>
    /// Keeps the plugin from finding the SteamCMD of the machine the tests run on; only one in the
    /// plugin's own install folder counts.
    /// </summary>
    public static void IsolateSteamCmd(IServiceCollection services)
        => services.AddSingleton(provider => new SteamCmdLocator(
            provider.GetRequiredService<SteamSettingsStore>(),
            provider.GetRequiredService<SteamPluginPaths>(),
            provider.GetRequiredService<IHttpClientFactory>(),
            NullLogger<SteamCmdLocator>.Instance) { SearchSystem = false });
}

/// <summary>Keeps the packages it is asked to import instead of importing them.</summary>
public sealed class RecordingImporter : IPackageImporter
{
    public List<(string Path, Guid? StorageLocationId)> Imported { get; } = [];

    public Guid RecordId { get; set; } = Guid.NewGuid();

    /// <summary>Called with the package before the import returns, while the file still exists.</summary>
    public Action<string>? Inspect { get; set; }

    public Task<PackageImportResult> ImportFileAsync(string packagePath, Guid? storageLocationId = null, ManifestType? manifestType = null, CancellationToken cancellationToken = default)
    {
        Imported.Add((packagePath, storageLocationId));
        Inspect?.Invoke(packagePath);

        return Task.FromResult(new PackageImportResult(RecordId, ManifestType.Game, 1));
    }

    public Task<PackageImportResult> ImportStreamAsync(Stream package, Guid? storageLocationId = null, ManifestType? manifestType = null, IProgress<long>? copyProgress = null, CancellationToken cancellationToken = default)
        => throw new NotSupportedException();
}

public sealed class FixedRedistributables(IReadOnlyList<RedistributableInfo> redistributables) : IRedistributableProvider
{
    public Task<IReadOnlyList<RedistributableInfo>> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(redistributables);
    public Task<RedistributableInfo?> GetAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(redistributables.FirstOrDefault(r => r.Id == id));
    public Task<RedistributableInfo?> FindAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult(redistributables.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase)));
    public Task<RedistributableInfo> AddAsync(RedistributableInfo redistributable, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<RedistributableInfo> UpdateAsync(RedistributableInfo redistributable, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}

/// <summary>A server with the given games, found by id or by their Steam app id.</summary>
public sealed class FakeGames : IGameProvider
{
    public List<(GameInfo Game, string? SteamAppId)> Games { get; } = [];

    public Task<GameInfo?> GetAsync(Guid id, CancellationToken cancellationToken = default)
        => Task.FromResult(Games.Select(g => g.Game).FirstOrDefault(g => g.Id == id));

    public Task<GameInfo?> FindByExternalIdAsync(string provider, string externalId, CancellationToken cancellationToken = default)
        => Task.FromResult(provider == "Steam" ? Games.FirstOrDefault(g => g.SteamAppId == externalId).Game : null);

    public Task<IReadOnlyList<GameInfo>> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<GameInfo>>(Games.Select(g => g.Game).ToList());
    public Task<IReadOnlyList<GameInfo>> GetAddonsAsync(Guid baseGameId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<GameInfo> AddAsync(GameInfo game, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<GameInfo> UpdateAsync(GameInfo game, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<Guid>> GetLinksAsync(Guid gameId, GameLinkKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SetLinksAsync(Guid gameId, GameLinkKind kind, IEnumerable<Guid> ids, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<string?> GetRedistributableOptionsAsync(Guid gameId, Guid redistributableId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task SetRedistributableOptionsAsync(Guid gameId, Guid redistributableId, string? optionsJson, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<GameExternalIdInfo>> GetExternalIdsAsync(Guid gameId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<GameExternalIdInfo> SetExternalIdAsync(Guid gameId, string provider, string externalId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RemoveExternalIdAsync(Guid gameId, string provider, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<GameCustomFieldInfo>> GetCustomFieldsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<IReadOnlyList<GameCustomFieldInfo>> GetCustomFieldsAsync(Guid gameId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task<GameCustomFieldInfo> SetCustomFieldAsync(Guid gameId, string name, string value, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    public Task RemoveCustomFieldAsync(Guid gameId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
