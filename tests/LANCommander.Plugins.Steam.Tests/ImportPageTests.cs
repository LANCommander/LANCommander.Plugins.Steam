using Bunit;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.ImportSources;
using LANCommander.Plugins.Steam.Jobs;
using LANCommander.Plugins.Steam.Pages;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;
using LANCommander.Server.UI.Extensions;
using LANCommander.Steam.Abstractions;
using LANCommander.Steam.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Plugins.Steam.Tests;

public class ImportPageTests : BunitContext
{
    private readonly TempDirectory _directory = new();

    private readonly SteamLibraryServiceTests.FakeLibrarySource _library = new();

    public ImportPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddLANCommanderServerUI();
        Services.AddLogging();

        FakeHost.AddProviders(Services);
        Services.AddScoped<IStorageLocationProvider, FakeStorageLocations>();

        SteamPlugin.AddSteamServices(Services, _ => _directory.PluginPaths);
        FakeHost.IsolateSteamCmd(Services);

        Services.AddSingleton<ISteamLibrarySource>(_library);
        Services.AddHttpClient<SteamLibraryClient>().ConfigurePrimaryHttpMessageHandler(() => new FakeHttpHandler(_ => FakeHttpHandler.NotFound()));
    }

    /// <summary>Puts a SteamCMD where the plugin installs one, for the pages to find.</summary>
    private void InstallSteamCmd()
    {
        Directory.CreateDirectory(_directory.PluginPaths.SteamCmd);
        File.WriteAllText(Path.Combine(_directory.PluginPaths.SteamCmd, OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd.sh"), "");
    }

    private async Task SignInAsync(string username)
        => await Services.GetRequiredService<ISteamCmdProfileStore>().SaveAsync(new SteamCmdProfile { Username = username });

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
            _directory.Dispose();
    }

    [Fact]
    public void TheLibraryOffersToSetUpSteamCmdFirst()
    {
        var page = Render<LibraryPage>();

        page.WaitForAssertion(() => Assert.Contains("SteamCMD isn't installed", page.Markup));
    }

    [Fact]
    public void TheLibraryAsksForAnAccountOnceSteamCmdIsThere()
    {
        InstallSteamCmd();

        var page = Render<LibraryPage>();

        page.WaitForAssertion(() => Assert.Contains("No Steam accounts", page.Markup));
    }

    [Fact]
    public async Task TheLibraryListsTheGamesOfTheSignedInAccountsWithTheirSize()
    {
        InstallSteamCmd();
        await SignInAsync("someone");

        var page = Render<LibraryPage>();

        // Read in the background when the page opens
        page.WaitForAssertion(() =>
        {
            Assert.Contains("Portal 2", page.Markup);
            Assert.Contains("4.7 GB", page.Markup);
            Assert.Contains("Create package script", page.Markup);
        }, TimeSpan.FromSeconds(5));

        Assert.DoesNotContain("App 620", page.Markup);
        Assert.DoesNotContain("Soundtrack", page.Markup);
    }

    [Fact]
    public async Task ABuildPickedForAGameIsQueuedWithIt()
    {
        InstallSteamCmd();
        await SignInAsync("someone");

        // The page, and somewhere for its dialogs to open, as the server's layout has
        var page = Render(builder =>
        {
            builder.OpenComponent<LANCommander.Server.UI.Controls.ComponentHost>(0);
            builder.CloseComponent();
            builder.OpenComponent<LibraryPage>(1);
            builder.CloseComponent();
        });

        page.WaitForAssertion(() => Assert.Contains("Portal 2", page.Markup), TimeSpan.FromSeconds(5));

        // Portal 2 is the second game, after Half-Life 2
        BuildButtons(page)[1].Click();

        page.WaitForAssertion(() => Assert.Contains("Previous_version", page.Markup, StringComparison.OrdinalIgnoreCase), TimeSpan.FromSeconds(5));

        await page.InvokeAsync(() => page.FindComponents<LANCommander.Server.UI.Controls.Select<string>>()
            .Single(select => select.Instance.Items?.Any(item => item.Value == "previous_version") == true)
            .Instance.ValueChanged.InvokeAsync("previous_version"));

        page.FindAll(".lc-dialog button").First(button => button.TextContent.Trim() == "Use this build").Click();

        page.WaitForAssertion(() => Assert.Equal("previous_version", BuildButtons(page)[1].TextContent.Trim()));

        // Picking a build picks the game too
        page.FindAll("button").First(button => button.TextContent.Trim() == "Import 1 game").Click();

        var job = Assert.Single(Services.GetRequiredService<SteamImportJobService>().Jobs);

        Assert.Equal(620u, job.AppId);
        Assert.Equal("previous_version", job.Build?.Branch);
        Assert.Equal("1200", job.Build?.Version);
    }

    private static List<AngleSharp.Dom.IElement> BuildButtons(IRenderedComponent<Microsoft.AspNetCore.Components.IComponent> page)
        => page.FindAll("button[title='Choose which build to import']").ToList();

    [Fact]
    public void TheSettingsPageSavesTheImportSettings()
    {
        var page = Render<SettingsPage>();

        page.WaitForAssertion(() => Assert.Contains("Work directory", page.Markup));

        Assert.DoesNotContain("Web API", page.Markup);

        page.Find("input[placeholder]").Change(@"D:\Steam work");
        page.FindAll("button").First(button => button.TextContent.Trim() == "Save").Click();

        page.WaitForAssertion(() =>
            Assert.Equal(@"D:\Steam work", Services.GetRequiredService<SteamSettingsStore>().Current.WorkDirectory));
    }

    [Fact]
    public void TheAccountsPageOffersToInstallSteamCmd()
    {
        var page = Render<AccountsPage>();

        page.WaitForAssertion(() => Assert.Contains("SteamCMD isn't installed", page.Markup));

        if (SteamCmdLocator.CanInstall)
            Assert.Contains(page.FindAll("button"), button => button.TextContent.Contains("Install SteamCMD"));
    }

    [Fact]
    public void TheImportsPageShowsQueuedImports()
    {
        Services.GetRequiredService<SteamImportJobService>()
            .Enqueue(new SteamImportRequest(620, "Portal 2", "someone", null, IncludePackageScript: true));

        var page = Render<ImportsPage>();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("Portal 2", page.Markup);
            Assert.Contains("package script", page.Markup);
        });
    }

    [Fact]
    public async Task TheImportDialogQueuesTheGamesPickedAndSaysWhereToFollowThem()
    {
        InstallSteamCmd();
        await SignInAsync("someone");

        var storage = Guid.NewGuid();
        IReadOnlyList<string>? completed = null;

        var context = new ImportSourceContext(
            ManifestType.Game,
            () => storage,
            (_, _) => throw new InvalidOperationException("The panel should queue the import, not hand back a package"),
            warnings =>
            {
                completed = warnings;
                return Task.CompletedTask;
            },
            () => Task.CompletedTask,
            CancellationToken.None);

        var panel = Render<SteamImportPanel>(parameters => parameters.Add(p => p.Context, context));

        panel.WaitForAssertion(() => Assert.Contains("Portal 2", panel.Markup), TimeSpan.FromSeconds(5));

        var import = panel.FindAll("button").First(button => button.TextContent.Contains("Import"));

        Assert.True(import.HasAttribute("disabled"));

        // The row's selection box; the first is the header's select-all
        panel.FindAll("tbody input[type='checkbox']").First().Change(true);

        panel.FindAll("button").First(button => button.TextContent.Contains("Import")).Click();

        panel.WaitForAssertion(() => Assert.NotNull(completed));

        var job = Assert.Single(Services.GetRequiredService<SteamImportJobService>().Jobs);

        // The first row, by name
        Assert.Equal(220u, job.AppId);
        Assert.Equal("someone", job.Username);
        Assert.Equal(storage, job.StorageLocationId);
        Assert.True(job.IncludePackageScript);
        Assert.Contains("Half-Life 2 is downloading from Steam in the background", Assert.Single(completed!));
    }

    [Fact]
    public void TheImportDialogSaysWhichGamesWereAlreadyImporting()
    {
        var messages = SteamImportPanelMessages.Describe(null, 1, ["Half-Life 2"]);

        Assert.Equal(2, messages.Count);
        Assert.StartsWith("1 game is downloading", messages[0]);
        Assert.Equal("Already being imported, so not queued again: Half-Life 2.", messages[1]);
    }

    private sealed class FakeStorageLocations : IStorageLocationProvider
    {
        public Task<IReadOnlyList<StorageLocationInfo>> GetAsync(StorageLocationType type, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StorageLocationInfo>>([new StorageLocationInfo(Guid.NewGuid(), @"D:\Archives", type, true)]);
    }
}
