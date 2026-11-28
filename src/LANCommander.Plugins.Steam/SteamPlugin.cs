using System.Net.Http.Headers;
using System.Reflection;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.ImportSources;
using LANCommander.Plugins.Steam.Jobs;
using LANCommander.Plugins.Steam.Media;
using LANCommander.Plugins.Steam.Packaging;
using LANCommander.Plugins.Steam.PowerShell;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.SDK.Plugins;
using LANCommander.Server.Plugins;
using LANCommander.Steam;
using LANCommander.Steam.Abstractions;
using LANCommander.Steam.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

[assembly: LANCommanderPlugin(
    typeof(LANCommander.Plugins.Steam.SteamPlugin),
    Id = LANCommander.Plugins.Steam.SteamPlugin.PluginId,
    // Steam left the core in 2.2.0, and import sources, which the Steam library is offered as in
    // the import dialog, arrived in 2.2.1
    MinHostVersion = "2.2.1",
    Hosts = PluginHost.Server)]

namespace LANCommander.Plugins.Steam;

/// <summary>
/// Adds Steam to the server: SteamCMD with the accounts it signs in with and a page to manage them,
/// importing the games those accounts own, the SteamCMD and store cmdlets for scripts, and the
/// Steam store as a source in the media search.
/// </summary>
public sealed class SteamPlugin : IPlugin
{
    public const string PluginId = "lancommander.steam";

    public string Id => PluginId;
    public string Name => "Steam";
    public string Version => typeof(SteamPlugin).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public string Author => "LANCommander";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IServerRouteAssemblyExtension>(new SteamRouteAssembly());
        services.AddSingleton<IServerNavigationExtension, SteamNavigation>();
        services.AddSingleton<IImportSourceExtension, SteamImportSource>();

        // IPackageImporter, IStorageLocationProvider, IRedistributableProvider and IGameProvider
        // come from the server
        AddSteamServices(services, _ => SteamPluginPaths.ForHost());

        services.AddHostedService<SteamImportWorker>();
    }

    public Task InitializeAsync(PluginContext context, CancellationToken cancellationToken)
    {
        // Reading the history now, rather than on first use, settles imports a restart cut short
        // before anyone looks at them.
        var jobs = context.Services.GetRequiredService<SteamImportJobService>();
        var paths = context.Services.GetRequiredService<SteamPluginPaths>();

        // Every SteamCMD session shares one home, and with it the sign-ins SteamCMD saves
        LANCommander.Steam.Services.SteamCmdEnvironment.Home = paths.SteamCmdHome;

        context.Logger.LogInformation(
            "Steam plugin keeps its state in {Root}; SteamCMD is {Path}; {Count} import(s) in history",
            paths.Root,
            context.Services.GetRequiredService<SteamCmdLocator>().Find() ?? "not found; install it from the Accounts tab",
            jobs.Jobs.Count);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Registers everything the plugin needs that does not come from the host, so the tests can
    /// build the same container around a scratch directory.
    /// </summary>
    internal static void AddSteamServices(IServiceCollection services, Func<IServiceProvider, SteamPluginPaths> paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton(provider => new SteamSettingsStore(
            provider.GetRequiredService<SteamPluginPaths>(),
            provider.GetService<IConfiguration>()));
        services.AddSingleton<ISteamCmdProfileStore>(provider => new SteamCmdProfileStore(
            provider.GetRequiredService<SteamPluginPaths>(),
            provider.GetService<IConfiguration>()));
        services.AddHttpClient(nameof(SteamCmdLocator));
        services.AddSingleton<SteamCmdLocator>();
        services.AddSingleton(provider => new SteamCmdServiceFactory(
            provider.GetRequiredService<SteamCmdLocator>(),
            provider.GetRequiredService<SteamSettingsStore>(),
            provider.GetRequiredService<ISteamCmdProfileStore>(),
            provider.GetService<ILoggerFactory>()));

        services.AddHttpClient<ISteamWebApiService, SteamWebApiService>();

        services.AddSingleton<SteamClient>();
        services.AddSingleton<IMediaGrabberExtension, SteamMediaGrabber>();

        services.AddSingleton<IPluginPowerShellExtension, SteamPowerShellExtension>();

        // Importing
        var userAgent = new ProductInfoHeaderValue("LANCommander-Steam", typeof(SteamPlugin).Assembly.GetName().Version?.ToString(3) ?? "0");

        services.AddHttpClient<SteamLibraryClient>(client => client.DefaultRequestHeaders.UserAgent.Add(userAgent));
        services.AddSingleton<ISteamLibrarySource, SteamCmdLibrarySource>();
        services.AddSingleton<SteamLibraryService>();
        services.AddSingleton<SteamImportMapStore>();
        services.AddSingleton(provider => new SteamImportJobService(
            provider.GetRequiredService<SteamPluginPaths>(),
            provider.GetRequiredService<ILogger<SteamImportJobService>>()));
        services.AddSingleton<ISteamContentUpdater, SteamContentUpdater>();
        services.AddTransient<SteamArtwork>();
        services.AddScoped<ISteamImportExecutor, SteamImportExecutor>();
    }

    private sealed class SteamRouteAssembly : IServerRouteAssemblyExtension
    {
        public Assembly Assembly => typeof(SteamPlugin).Assembly;
    }

    /// <summary>The plugin's one entry in the navigation; its pages link to each other.</summary>
    private sealed class SteamNavigation : IServerNavigationExtension
    {
        public string Id => $"{PluginId}.library";
        public string Label => "Steam";
        public string Href => SteamRoutes.Library;
        public string? Icon => "SteamLogo";
        public int Order => 100;
    }
}

/// <summary>The plugin's pages.</summary>
public static class SteamRoutes
{
    /// <summary>The signed-in Steam accounts, and SteamCMD.</summary>
    public const string Accounts = "/Plugins/Steam/Accounts";
    public const string Library = "/Plugins/Steam";
    public const string Imports = "/Plugins/Steam/Imports";
    public const string Settings = "/Plugins/Steam/Settings";
}
