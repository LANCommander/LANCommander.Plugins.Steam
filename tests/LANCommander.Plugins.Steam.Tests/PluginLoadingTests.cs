using System.Reflection;
using System.Runtime.Loader;
using LANCommander.SDK.Plugins;
using LANCommander.Server.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LANCommander.Plugins.Steam.Tests;

/// <summary>
/// Loads the built drop-in folder the way the server does, to prove it carries what it needs and
/// nothing that would load a second copy of a host type.
/// </summary>
// Building the services hands them to the cmdlets, which CmdletTests relies on
[Collection(nameof(CmdletTests))]
public class PluginLoadingTests : IDisposable
{
    private static readonly string[] PrivateAssemblies = ["LANCommander.Plugins.Steam", "LANCommander.Steam", "HtmlAgilityPack"];

    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void TheDropInFolderHoldsOnlyThePluginsOwnAssemblies()
    {
        var assemblies = Directory.GetFiles(PluginOutputDirectory(), "*.dll").Select(Path.GetFileNameWithoutExtension).Order();

        Assert.Equal(PrivateAssemblies.Order(), assemblies);
        Assert.Empty(Directory.GetDirectories(PluginOutputDirectory()));
    }

    [Fact]
    public void TheServerLoadsThePluginAndItSharesTheHostsTypes()
    {
        var services = new ServiceCollection();
        var loader = new PluginLoaderService();

        loader.DiscoverAndConfigure(services, PluginHost.Server, Deploy(), "2.2.1", NullLogger.Instance);

        var manifest = Assert.Single(loader.LoadedPlugins);

        Assert.Equal(SteamPlugin.PluginId, manifest.Id);

        // The extensions are the host's interface types, so the server can find them. One entry,
        // called Steam; the plugin's pages link to each other.
        var navigation = Assert.IsAssignableFrom<IServerNavigationExtension>(Activator.CreateInstance(
            Assert.Single(services, service => service.ServiceType == typeof(IServerNavigationExtension)).ImplementationType!,
            nonPublic: true));

        Assert.Equal("Steam", navigation.Label);
        Assert.Equal(SteamRoutes.Library, navigation.Href);
        Assert.Null(navigation.Section);

        // Imports run in the background
        Assert.Contains(services, service => service.ImplementationType?.Name == "SteamImportWorker");

        Assert.Single(services, service => service.ServiceType == typeof(IPluginPowerShellExtension));
        Assert.Single(services, service => service.ServiceType == typeof(IMediaGrabberExtension));

        var source = Assert.IsAssignableFrom<IImportSourceExtension>(Activator.CreateInstance(
            Assert.Single(services, service => service.ServiceType == typeof(IImportSourceExtension)).ImplementationType!));

        Assert.Equal("Steam", source.Name);
        Assert.Equal([LANCommander.SDK.Enums.ManifestType.Game], source.SupportedTypes);
        // The server only offers a component that takes the context as its Context parameter
        Assert.Equal(typeof(ImportSourceContext), source.Component.GetProperty("Context")!.PropertyType);

        var routes = (IServerRouteAssemblyExtension)services
            .Single(service => service.ServiceType == typeof(IServerRouteAssemblyExtension)).ImplementationInstance!;

        var pluginContext = AssemblyLoadContext.GetLoadContext(routes.Assembly);

        Assert.IsType<PluginLoadContext>(pluginContext);

        // Every assembly the plugin references resolves to the host's copy, except its own.
        foreach (var reference in AllReferences(routes.Assembly, pluginContext!))
        {
            var loaded = pluginContext!.LoadFromAssemblyName(reference);
            var expected = PrivateAssemblies.Contains(reference.Name) ? pluginContext : AssemblyLoadContext.Default;

            Assert.True(
                AssemblyLoadContext.GetLoadContext(loaded) == expected,
                $"{reference.Name} loaded into {AssemblyLoadContext.GetLoadContext(loaded)?.Name}");
        }
    }

    [Theory]
    [InlineData("2.1.16", false)]
    // 2.2.0 has no import sources, which the plugin's types refer to
    [InlineData("2.2.0", false)]
    [InlineData("2.2.1", true)]
    [InlineData("2.3.0", true)]
    public void TheServerSkipsThePluginOnHostsItCannotRunOn(string hostVersion, bool loads)
    {
        var loader = new PluginLoaderService();

        loader.DiscoverAndConfigure(new ServiceCollection(), PluginHost.Server, Deploy(), hostVersion, NullLogger.Instance);

        Assert.Equal(loads, loader.LoadedPlugins.Count == 1);
    }

    [Fact]
    public void EveryServiceThePluginRegistersCanBeBuilt()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        FakeHost.AddProviders(services);

        SteamPlugin.AddSteamServices(services, _ => _directory.PluginPaths);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });

        Assert.NotNull(provider.GetRequiredService<SteamCmdServiceFactory>().Create());
        Assert.NotNull(provider.GetRequiredService<LANCommander.Steam.Abstractions.ISteamWebApiService>());
        Assert.Single(provider.GetServices<IPluginPowerShellExtension>());
        Assert.Equal("Steam", Assert.Single(provider.GetServices<IMediaGrabberExtension>()).Name);
    }

    private string Deploy()
    {
        var root = Path.Combine(_directory.Path, "Plugins");
        var folder = Path.Combine(root, "LANCommander.Plugins.Steam");

        Directory.CreateDirectory(folder);

        foreach (var file in Directory.GetFiles(PluginOutputDirectory()))
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));

        return root;
    }

    private static string PluginOutputDirectory()
        => typeof(PluginLoadingTests).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(attribute => attribute.Key == "PluginOutputDirectory").Value!;

    /// <summary>The LANCommander and HtmlAgilityPack assemblies reachable from the plugin.</summary>
    private static IEnumerable<AssemblyName> AllReferences(Assembly root, AssemblyLoadContext context)
    {
        var seen = new HashSet<string>();
        var pending = new Queue<Assembly>([root]);

        while (pending.TryDequeue(out var assembly))
        {
            foreach (var reference in assembly.GetReferencedAssemblies())
            {
                if (reference.Name is not { } name
                    || !(name.StartsWith("LANCommander.", StringComparison.Ordinal) || name == "HtmlAgilityPack")
                    || !seen.Add(name))
                    continue;

                yield return reference;

                var loaded = context.LoadFromAssemblyName(reference);

                if (PrivateAssemblies.Contains(name))
                    pending.Enqueue(loaded);
            }
        }
    }
}
