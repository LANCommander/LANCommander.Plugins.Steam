using Bunit;
using LANCommander.Plugins.Steam.Pages;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.Server.UI.Extensions;
using LANCommander.Steam.Abstractions;
using LANCommander.Steam.Models;
using Microsoft.Extensions.DependencyInjection;

namespace LANCommander.Plugins.Steam.Tests;

public class SteamCmdPageTests : BunitContext
{
    private readonly TempDirectory _directory = new();

    public SteamCmdPageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddLANCommanderServerUI();
        Services.AddLogging();

        SteamPlugin.AddSteamServices(Services, _ => _directory.PluginPaths);
        FakeHost.IsolateSteamCmd(Services);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
            _directory.Dispose();
    }

    private string FakeSteamCmd(string folder)
    {
        var path = Path.Combine(_directory.Path, folder, OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd.sh");

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "");

        return path;
    }

    [Fact]
    public void WithSteamCmdThePageOffersToSignInWhenThereAreNoAccounts()
    {
        var steamCmd = FakeSteamCmd("SteamCMD");

        Services.GetRequiredService<SteamSettingsStore>().Save(new SteamPluginSettings { SteamCmdPath = steamCmd });

        var page = Render<AccountsPage>();

        page.WaitForAssertion(() =>
        {
            Assert.Contains(steamCmd, page.Markup);
            Assert.Contains("Add a Steam account", page.Markup);
            Assert.Contains("Sign in", page.Markup);
        });

        Assert.DoesNotContain("Steam ID", page.Markup);
    }

    [Fact]
    public async Task APathEnteredIsSavedAndTheAccountsAreKept()
    {
        await Services.GetRequiredService<ISteamCmdProfileStore>()
            .SaveAsync(new SteamCmdProfile { Username = "alice", InstallDirectory = "before" });

        var steamCmd = FakeSteamCmd("elsewhere");
        var page = Render<AccountsPage>();

        page.WaitForAssertion(() => Assert.Contains("SteamCMD isn't installed", page.Markup));

        page.Find("input[placeholder='steamcmd']").Change(steamCmd);
        page.FindAll("button").First(button => button.TextContent.Trim() == "Save").Click();

        page.WaitForAssertion(() =>
        {
            Assert.Equal(steamCmd, new SteamSettingsStore(_directory.PluginPaths).Current.SteamCmdPath);
            Assert.Contains("alice", page.Markup);
        });

        Assert.Equal("alice", Assert.Single(await new SteamCmdProfileStore(_directory.PluginPaths).GetAllAsync()).Username);
    }
}
