using LANCommander.Steam.Enums;
using LANCommander.Plugins.Steam.Jobs;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.Steam.Models;
using LANCommander.Steam.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace LANCommander.Plugins.Steam.Tests;

public class SteamCmdLibraryOutputTests
{
    // As SteamCMD prints them; apps lists stop at 32 entries
    private const string Licenses = """
        Logging in user 'someone' [U:1:1] to Steam Public...OK
        Waiting for user info...OK
        License packageID 0:
         - State   : Active (flags 0x200) - Purchased : Thu Jan  4 20:33:16 2007 in "", Complimentary
         - Apps	: 5, 7, 440,  (3 in total)
         - Depots   : 1, 2,  (2 in total)
        License packageID 7:
         - State   : Active, Borrowed (flags 0x4200) - Purchased : Wed Jul  8 00:16:29 2020 in "US", Family Group
         - Original Owner : 7545268
         - Apps	: 10, 80,  (2 in total)
         - Depots   : 0, 95,  (2 in total)
        License packageID 11:
         - State   : Active (flags 0x200) - Purchased : Sun Aug 26 00:50:57 2007 in "US", Credit Card
         - Apps	: 220, 240, 380,  (3 in total)
         - Depots   : 221, 241,  (2 in total)
        License packageID 12:
         - State   : Inactive (flags 0x0) - Purchased : Sun Aug 26 00:50:57 2007 in "US", Credit Card
         - Apps	: 999,  (1 in total)
         - Depots   : 0,  (1 in total)
        License packageID 378778:
         - State   : Active (flags 0x200) - Purchased : Fri Dec 30 00:05:27 2022 in "US", Credit Card
         - Apps	: 1118310, 1205330, ... (71 in total)
         - Depots   : 1, ... (90 in total)
        """;

    [Fact]
    public void LicensesSayWhatTheAccountOwnsOutright()
    {
        var licenses = SteamCmdLibraryReader.ParseLicenses(Licenses);

        Assert.Equal([0u, 7u, 11u, 12u, 378778u], licenses.Select(license => license.PackageId));
        Assert.Equal([11u, 378778u], licenses.Where(license => license.Owned).Select(license => license.PackageId));
        Assert.True(licenses.Single(license => license.PackageId == 7).Borrowed);
        Assert.False(licenses.Single(license => license.PackageId == 12).Active);
        Assert.Equal([220u, 240u, 380u], licenses.Single(license => license.PackageId == 11).AppIds);

        var truncated = licenses.Single(license => license.PackageId == 378778);

        Assert.True(truncated.Truncated);
        Assert.Equal([1118310u, 1205330u], truncated.AppIds);
    }

    [Fact]
    public void APackagesInfoListsAllItsApps()
    {
        var packages = SteamCmdLibraryReader.ParsePackageApps("""
            PackageID : 378778, change number : 39960572/39960572
            "378778"
            {
            	"packageid"		"378778"
            	"appids"
            	{
            		"0"		"1118310"
            		"1"		"1205330"
            		"2"		"1205580"
            	}
            	"depotids"
            	{
            		"0"		"1118311"
            	}
            }
            """);

        Assert.Equal([1118310u, 1205330u, 1205580u], packages[378778]);
    }

    [Fact]
    public void AppInfoGivesTheNameKindAndWindowsSize()
    {
        var apps = SteamCmdLibraryReader.ParseAppInfo("""
            AppID : 220, change number : 40848467/40848467, last change : Sun Nov 15 03:23:06 2026
            "220"
            {
            	"common"
            	{
            		"name"		"Half-Life 2"
            		"type"		"Game"
            		"oslist"		"windows,macos,linux"
            		"icon"		"fcfb366051782b8ebf2aa297f3b746395858cb62"
            	}
            	"depots"
            	{
            		"markdlcdepots"		"1"
            		"221"
            		{
            			"manifests" { "public" { "size"		"1000" "download"		"500" } }
            		}
            		"222"
            		{
            			"config" { "oslist"		"windows" }
            			"manifests" { "public" { "size"		"200" } }
            		}
            		"223"
            		{
            			"config" { "oslist"		"macos" }
            			"manifests" { "public" { "size"		"300" } }
            		}
            		"224"
            		{
            			"config" { "oslist"		"windows" "language"		"german" }
            			"manifests" { "public" { "size"		"50" } }
            		}
            		"225"
            		{
            			"dlcappid"		"340"
            			"manifests" { "public" { "size"		"70" } }
            		}
            		"226"
            		{
            			"config" { "oslist"		"windows" "osarch"		"32" }
            			"manifests" { "public" { "size"		"80" } }
            		}
            		"227"
            		{
            			"config" { "oslist"		"windows" "osarch"		"64" }
            			"manifests" { "public" { "size"		"90" } }
            		}
            		"228"
            		{
            			"depotfromapp"		"215"
            		}
            	}
            }
            AppID : 240, change number : 1/1, last change : Sun Nov 15 03:23:06 2026
            "240"
            {
            	"common"
            	{
            		"name"		"Some DLC"
            		"type"		"DLC"
            	}
            }
            """);

        Assert.Equal([220u, 240u], apps.Select(app => app.AppId));

        var game = apps[0];

        Assert.Equal("Half-Life 2", game.Name);
        Assert.True(game.IsGame);
        Assert.Equal("40848467", game.ChangeNumber);
        // Every platform's depot, Windows', and the 64-bit one; not the Mac, German, DLC or 32-bit ones
        Assert.Equal(1000 + 200 + 90, game.Size);
        Assert.Equal("https://media.steampowered.com/steamcommunity/public/images/apps/220/fcfb366051782b8ebf2aa297f3b746395858cb62.jpg", game.IconUrl);

        Assert.False(apps[1].IsGame);
        Assert.Null(apps[1].Size);
    }

    [Fact]
    public void TheAccountsSteamCmdRemembersAreReadFromItsConfig()
    {
        var accounts = SteamCmdLibraryReader.ParseRememberedAccounts("""
            "InstallConfigStore"
            {
            	"Software"
            	{
            		"Valve"
            		{
            			"Steam"
            			{
            				"CellID"		"1"
            				"Accounts"
            				{
            					"someone"
            					{
            						"SteamID"		"76561197960287930"
            					}
            				}
            			}
            		}
            	}
            }
            """);

        Assert.Equal(["someone"], accounts);
    }
}

public class SteamLibraryServiceTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task TheLibraryListsTheWindowsGamesAnAccountOwns()
    {
        var source = new FakeLibrarySource();
        var library = await LibraryFor(source, "someone");

        await library.ReadAccountAsync("someone", force: false, CancellationToken.None);

        var games = await library.GetGamesAsync(null);

        // Not the DLC, nor the game with no Windows version
        Assert.Equal(["Half-Life 2", "Portal 2"], games.Select(game => game.Name));
        Assert.Equal(5_000_000_000, games.Single(game => game.AppId == 620).Size);
        Assert.All(games, game => Assert.Equal("someone", game.Username));

        var status = Assert.Single(await library.GetStatusAsync("someone"));

        Assert.False(status.Reading);
        Assert.NotNull(status.ReadOn);
        Assert.Null(status.Error);
    }

    [Fact]
    public async Task ReadingAgainOnlyLooksUpNewApps()
    {
        var source = new FakeLibrarySource();
        var library = await LibraryFor(source, "someone");

        await library.ReadAccountAsync("someone", force: false, CancellationToken.None);

        source.Owned.Add(400);

        // A fresh service reads what the first stored
        var again = await LibraryFor(source, "someone");

        Assert.Equal(2, (await again.GetGamesAsync(null)).Count);

        await again.ReadAccountAsync("someone", force: false, CancellationToken.None);

        Assert.Equal([400u], source.Requested.Last());
        Assert.Contains("Portal", (await again.GetGamesAsync("someone")).Select(game => game.Name));
    }

    [Fact]
    public async Task AFailedReadSaysWhy()
    {
        var source = new FakeLibrarySource { Failure = new SteamLibraryReadException("SteamCMD could not sign in as someone: it is not signed in.") };
        var library = await LibraryFor(source, "someone");

        await library.ReadAccountAsync("someone", force: false, CancellationToken.None);

        Assert.Equal("SteamCMD could not sign in as someone: it is not signed in.", Assert.Single(await library.GetStatusAsync(null)).Error);
        Assert.Empty(await library.GetGamesAsync(null));
    }

    private async Task<SteamLibraryService> LibraryFor(FakeLibrarySource source, params string[] accounts)
    {
        var profiles = new SteamCmdProfileStore(_directory.PluginPaths);

        foreach (var account in accounts)
            await profiles.SaveAsync(new SteamCmdProfile { Username = account });

        return new SteamLibraryService(_directory.PluginPaths, profiles, source, NullLogger<SteamLibraryService>.Instance);
    }

    internal sealed class FakeLibrarySource : ISteamLibrarySource
    {
        public List<uint> Owned { get; } = [220, 620, 621, 700];

        public List<IReadOnlyCollection<uint>> Requested { get; } = [];

        public Exception? Failure { get; init; }

        private static readonly Dictionary<uint, SteamAppSummary> Apps = new()
        {
            [220] = new(220, "Half-Life 2", "Game", "windows,macos,linux", "abc", 6_000_000_000, "1"),
            [620] = new(620, "Portal 2", "game", null, null, 5_000_000_000, "1"),
            [621] = new(621, "Portal 2 Soundtrack", "DLC", null, null, null, "1"),
            [700] = new(700, "Linux Only", "Game", "linux", null, 1, "1"),
            [400] = new(400, "Portal", "Game", "windows", null, 3_000_000_000, "1"),
        };

        public Task<IReadOnlyList<uint>> GetOwnedAppIdsAsync(string username, CancellationToken cancellationToken)
            => Failure is not null ? Task.FromException<IReadOnlyList<uint>>(Failure) : Task.FromResult<IReadOnlyList<uint>>(Owned.ToList());

        public int BuildReads { get; private set; }

        public Task<SteamAppBuilds?> GetBuildsAsync(uint appId, string? username, CancellationToken cancellationToken)
        {
            BuildReads++;

            return Task.FromResult<SteamAppBuilds?>(new SteamAppBuilds(
                appId,
                [
                    new SteamBranch("public", "2000", null, DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), false, 5_000_000_000),
                    new SteamBranch("previous_version", "1200", "The previous version", DateTimeOffset.FromUnixTimeSeconds(1_600_000_000), false, 4_000_000_000),
                    new SteamBranch("beta", "2100", null, DateTimeOffset.FromUnixTimeSeconds(1_710_000_000), true, null),
                ],
                [
                    new SteamDepot(appId + 1, "Content", new Dictionary<string, string> { ["public"] = "111", ["previous_version"] = "222" }),
                ]));
        }

        public Task<IReadOnlyList<SteamAppSummary>> GetAppInfoAsync(string username, IReadOnlyCollection<uint> appIds, IProgress<int>? progress, CancellationToken cancellationToken)
        {
            Requested.Add(appIds.ToList());

            progress?.Report(appIds.Count);

            return Task.FromResult<IReadOnlyList<SteamAppSummary>>(appIds.Where(Apps.ContainsKey).Select(id => Apps[id]).ToList());
        }
    }
}

public class SteamCmdLocatorTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void ASteamCmdThePluginInstalledIsFoundAndSaved()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        var executable = Path.Combine(_directory.PluginPaths.SteamCmd, OperatingSystem.IsWindows() ? "steamcmd.exe" : "steamcmd.sh");

        Directory.CreateDirectory(_directory.PluginPaths.SteamCmd);
        File.WriteAllText(executable, "");

        Assert.Equal(executable, Locator(settings).Find());
        Assert.Equal(executable, new SteamSettingsStore(_directory.PluginPaths).Current.SteamCmdPath);
    }

    [Fact]
    public void ASavedPathIsUsedWhileItExists()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        var executable = Path.Combine(_directory.Path, "elsewhere", "steamcmd.exe");

        Directory.CreateDirectory(Path.GetDirectoryName(executable)!);
        File.WriteAllText(executable, "");

        settings.Save(settings.Current with { SteamCmdPath = executable });

        Assert.Equal(executable, Locator(settings).Find());
    }

    private SteamCmdLocator Locator(SteamSettingsStore settings)
        => new(
            settings,
            _directory.PluginPaths,
            new ServiceCollection().AddHttpClient().BuildServiceProvider().GetRequiredService<IHttpClientFactory>(),
            NullLogger<SteamCmdLocator>.Instance);
}

public class SteamCmdAccountLockTests
{
    [Fact]
    public async Task OneSessionAtATimeSignsInAsAnAccount()
    {
        var username = $"lock_{Guid.NewGuid():N}";

        using (await SteamCmdAccountLock.AcquireAsync(username))
        {
            Assert.True(SteamCmdAccountLock.IsHeld(username.ToUpperInvariant()));

            var second = SteamCmdAccountLock.AcquireAsync(username);

            await Task.Delay(50);
            Assert.False(second.IsCompleted);

            // Another account, and anonymous sessions, are not held up
            using (await SteamCmdAccountLock.AcquireAsync($"{username}_other"))
            using (await SteamCmdAccountLock.AcquireAsync("anonymous"))
            {
            }

            _ = second.ContinueWith(task => task.Result.Dispose(), TaskScheduler.Default);
        }

        await Task.Delay(50);
        Assert.False(SteamCmdAccountLock.IsHeld(username));
    }

    [Theory]
    [InlineData("+login someone +quit", "someone")]
    [InlineData("+login someone hunter2 +quit", "someone")]
    [InlineData("+@sSteamCmdForcePlatformType windows +login anonymous +app_update 90", "anonymous")]
    [InlineData("+logout someone +quit", "someone")]
    [InlineData("+quit", null)]
    public void TheAccountIsReadFromTheCommandLine(string arguments, string? expected)
        => Assert.Equal(expected, SteamCmdAccountLock.AccountIn(arguments));
}

public class SteamBuildTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void AppInfoGivesTheBranchesAndTheManifestOfEachWindowsDepot()
    {
        var builds = Assert.Single(SteamCmdLibraryReader.ParseBuilds("""
            AppID : 413150, change number : 27000000/0, last change : Sun Nov 15 03:23:06 2026
            "413150"
            {
            	"depots"
            	{
            		"229002" { "config" { "oslist" "windows" } "depotfromapp" "228980" "sharedinstall" "1" }
            		"413151"
            		{
            			"name" "Stardew Valley Content"
            			"config" { "oslist" "windows" }
            			"manifests"
            			{
            				"public" { "gid" "4278718763097142923" "size" "691846347" }
            				"legacy_1.5.6" { "gid" "5609262347030774375" "size" "650810621" }
            			}
            		}
            		"413152" { "config" { "oslist" "macos" } "manifests" { "public" { "gid" "1" "size" "2" } } }
            		"branches"
            		{
            			"legacy_1.5.6" { "buildid" "8043676" "description" "The legacy 1.5.6 version" "timeupdated" "1710783857" }
            			"public" { "buildid" "16826371" "timeupdated" "1734826775" }
            			"beta" { "buildid" "16900000" "pwdrequired" "1" "timeupdated" "1734900000" }
            		}
            	}
            }
            """));

        Assert.Equal(413150u, builds.AppId);

        // The current release first, then the newest
        Assert.Equal(["public", "beta", "legacy_1.5.6"], builds.Branches.Select(branch => branch.Name).ToArray());

        var legacy = builds.Branches[2];

        Assert.Equal("8043676", legacy.BuildId);
        Assert.Equal("The legacy 1.5.6 version", legacy.Description);
        Assert.Equal(650810621, legacy.Size);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1710783857), legacy.UpdatedOn);
        Assert.False(legacy.PasswordRequired);
        Assert.True(builds.Branches[1].PasswordRequired);

        // The redistributable shared from another app and the Mac depot are not downloaded
        var depot = Assert.Single(builds.Depots);

        Assert.Equal(413151u, depot.Id);
        Assert.Equal("Stardew Valley Content", depot.Name);
        Assert.Equal("5609262347030774375", depot.Manifests["legacy_1.5.6"]);
    }

    [Fact]
    public void DepotsAreMergedIntoOneDirectory()
    {
        var first = Path.Combine(_directory.Path, "depot_1");
        var second = Path.Combine(_directory.Path, "depot_2");
        var destination = Path.Combine(_directory.Path, "content");

        Directory.CreateDirectory(Path.Combine(first, "bin"));
        Directory.CreateDirectory(Path.Combine(second, "data", "empty"));
        File.WriteAllText(Path.Combine(first, "bin", "game.exe"), "exe");
        File.WriteAllText(Path.Combine(first, "shared.txt"), "first");
        File.WriteAllText(Path.Combine(second, "shared.txt"), "second");

        SteamDepotDownloader.MoveContents(first, destination);
        SteamDepotDownloader.MoveContents(second, destination);

        Assert.Equal("exe", File.ReadAllText(Path.Combine(destination, "bin", "game.exe")));
        Assert.Equal("second", File.ReadAllText(Path.Combine(destination, "shared.txt")));
        Assert.True(Directory.Exists(Path.Combine(destination, "data", "empty")));
        Assert.False(Directory.Exists(first));
        Assert.False(Directory.Exists(second));
    }

    [Theory]
    [InlineData("previous_version", true)]
    [InlineData("legacy_1.5.6", true)]
    [InlineData("beta -betapassword x", false)]
    [InlineData("x\"", false)]
    public void OnlyPlainBranchNamesAreGivenToSteamCmd(string branch, bool valid)
        => Assert.Equal(valid, SteamAppDownloader.IsValidBranch(branch));

    [Fact]
    public void ABuildChoiceIsQueuedWithItsImport()
    {
        var jobs = new SteamImportJobService(_directory.PluginPaths, NullLogger<SteamImportJobService>.Instance);
        var build = new SteamBuildChoice { Branch = "previous_version", Version = "1200" };

        jobs.EnqueueAll(
            [new SteamOwnedGame(620, "Portal 2", "someone", null, null), new SteamOwnedGame(220, "Half-Life 2", "someone", null, null)],
            null,
            includePackageScript: false,
            new Dictionary<uint, SteamBuildChoice> { [620] = build, [220] = SteamBuildChoice.Latest });

        Assert.Equal(build, jobs.Jobs.Single(job => job.AppId == 620).Build);
        Assert.Null(jobs.Jobs.Single(job => job.AppId == 220).Build);

        // Kept across a restart, so a retry imports the same build
        var reloaded = new SteamImportJobService(_directory.PluginPaths, NullLogger<SteamImportJobService>.Instance);

        Assert.Equal("previous_version", reloaded.Jobs.Single(job => job.AppId == 620).Build?.Branch);
    }
}

public class SteamCmdSignInTests
{
    [Fact]
    public void ASignInCountsOnlyOnceSteamHasAcceptedIt()
    {
        var signedIn = SteamCmdSignIn.Read("""
            Loading Steam API...OK
            Logging in using cached credentials.
            Logging in user 'someone' [U:1:12345] to Steam Public...OK
            Waiting for client config...OK
            Waiting for user info...OK
            Unloading Steam API...OK
            """);

        Assert.True(signedIn.Succeeded);
    }

    [Fact]
    public void ASignInCountsWhenLinuxWarningsSplitTheLineSayingSo()
    {
        // As SteamCMD prints it in LANCommander's Docker image, the password typed at its prompt
        var signedIn = SteamCmdSignIn.Read("""
            Loading Steam API...CCompatManager::UpdateInvalidPlatformTracking: ignoring k_nAppIdAll, use YldRebuildInvalidPlatformTracking instead
            OK
            Cached credentials not found.

            password:
            Proceeding with login using username/password.
            Logging in user 'someone' [U:1:0] to Steam Public...This account is protected by a Steam Guard mobile authenticator.
            Please confirm the login in the Steam Mobile app on your phone.

            Waiting for confirmation...OK
            Waiting for client config...OK
            Waiting for user info...../clientdll/remotestoragefilesynccontext.cpp (956) : Assertion Failed: Failed to write file after download (2)

            ../clientdll/remotestoragefilesynccontext.cpp (956) : Assertion Failed: Failed to write file after download (2)

            ../clientdll/userremotestorage.cpp (4706) : bRet
            Waiting for compat in post-logon took: 0.118641sOK
            Unloading Steam API...OK
            """);

        Assert.True(signedIn.Succeeded);
        Assert.False(SteamCmdSignIn.Read("Waiting for user info...FAILED (Timeout)\nUnloading Steam API...OK").Succeeded);
    }

    [Theory]
    [InlineData("Logging in user 'someone' to Steam Public...\nPlease confirm the login in the Steam Mobile app on your phone.\nTwo-factor code:", SteamCmdStatus.SteamGuardRequired)]
    [InlineData("Logging in user 'someone' to Steam Public...\nThis computer has not been authenticated for your account using Steam Guard.\nSteam Guard code:", SteamCmdStatus.SteamGuardRequired)]
    [InlineData("Logging in user 'someone' to Steam Public...FAILED (Two-factor code mismatch)", SteamCmdStatus.SteamGuardRequired)]
    [InlineData("Logging in user 'someone' to Steam Public...FAILED (Invalid Password)", SteamCmdStatus.InvalidPassword)]
    [InlineData("Logging in user 'someone' to Steam Public...\nCached credentials not found.\npassword:", SteamCmdStatus.InvalidPassword)]
    [InlineData("Logging in user 'someone' to Steam Public...\nPlease confirm the login in the Steam Mobile app on your phone.", SteamCmdStatus.SteamGuardRequired)]
    [InlineData("Logging in user 'someone' to Steam Public...FAILED (Rate Limit Exceeded)", SteamCmdStatus.Error)]
    [InlineData("Loading Steam API...OK\nUnloading Steam API...OK", SteamCmdStatus.Error)]
    public void AFailedSignInSaysWhy(string output, SteamCmdStatus status)
    {
        // SteamCMD's exit code is 0 for some of these, so only the output tells
        var result = SteamCmdSignIn.Read(output);

        Assert.False(result.Succeeded);
        Assert.Equal(status, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public void TheLoggedOutputHidesThePassword()
        => Assert.DoesNotContain("hunter2", SteamCmdSignIn.Tail("Logging in user 'someone' hunter2\nFAILED", secrets: ["hunter2", null]));
}
