using System.IO.Compression;
using System.Management.Automation.Language;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.Jobs;
using LANCommander.Plugins.Steam.Packaging;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using LANCommander.Server.Plugins;
using LANCommander.Steam.Abstractions;
using LANCommander.Steam.Models.SteamCmdNet;
using LANCommander.Steam.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Plugins.Steam.Tests;

public class SteamCmdOutputTests
{
    [Fact]
    public void ProgressIsReadFromSteamCmdsUpdateLine()
    {
        var progress = SteamAppDownloader.Parse(" Update state (0x61) downloading, progress: 25.00 (250 / 1000)");

        Assert.NotNull(progress);
        Assert.Equal(0.25, progress.Value.Fraction);
        Assert.Equal(250, progress.Value.BytesCompleted);
        Assert.Equal(1000, progress.Value.BytesTotal);
        Assert.Equal("downloading", progress.Value.Message);
    }

    [Fact]
    public void OtherLinesAreNotProgress()
        => Assert.Null(SteamAppDownloader.Parse("Logging in user 'someone' to Steam Public...OK"));

    [Theory]
    [InlineData("ERROR! Failed to install app '220' (No subscription)", "the account does not own it.")]
    [InlineData("Cached credentials not found.", "the account is not signed in. Sign in again under Steam, on the Accounts tab.")]
    [InlineData("ERROR! Failed to install app '220' (Disk write failure)", "Failed to install app '220' (Disk write failure)")]
    [InlineData("Success! App '220' fully installed.", null)]
    public void FailuresAreExplained(string line, string? expected)
        => Assert.Equal(expected, SteamAppDownloader.Failure(line));

    [Fact]
    public void TheBuildIsReadFromTheAppManifest()
    {
        using var directory = new TempDirectory();

        Directory.CreateDirectory(Path.Combine(directory.Path, "steamapps"));
        File.WriteAllText(
            Path.Combine(directory.Path, "steamapps", "appmanifest_220.acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"220\"\n\t\"buildid\"\t\t\"1234567\"\n}\n");

        Assert.Equal("1234567", SteamAppDownloader.ReadBuildId(directory.Path, 220));
        Assert.Null(SteamAppDownloader.ReadBuildId(directory.Path, 221));
    }
}

public class SteamLibraryClientTests
{
    [Fact]
    public async Task StoreDetailsAreRead()
    {
        var handler = new FakeHttpHandler(_ => FakeHttpHandler.Json(StoreDetails));

        var details = await new SteamLibraryClient(new HttpClient(handler)).GetAppDetailsAsync(620);

        Assert.NotNull(details);
        Assert.Equal("Portal 2", details.Name);
        Assert.Equal(["Valve"], details.Developers);
        Assert.True(details.Platforms!.Windows);
        Assert.Equal(2, details.Screenshots!.Count);
        Assert.Equal([81613L, 256000001L], details.Movies!.Select(movie => movie.Id));
    }

    internal const string StoreDetails = """
        {"620":{"success":true,"data":{
          "type":"game","name":"Portal 2","steam_appid":620,
          "short_description":"The &quot;Perpetual Testing Initiative&quot; <b>continues</b>.",
          "developers":["Valve"],"publishers":["Valve"],
          "genres":[{"id":"1","description":"Action"},{"id":"25","description":"Adventure"}],
          "categories":[{"id":2,"description":"Single-player"},{"id":9,"description":"Co-op"}],
          "release_date":{"coming_soon":false,"date":"18 Apr, 2011"},
          "platforms":{"windows":true,"mac":true,"linux":true},
          "screenshots":[
            {"id":0,"path_thumbnail":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/620/ss_aaa.600x338.jpg","path_full":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/620/ss_aaa.1920x1080.jpg?t=1"},
            {"id":1,"path_thumbnail":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/620/ss_bbb.600x338.jpg","path_full":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/620/ss_bbb.1920x1080.jpg?t=1"}],
          "movies":[
            {"id":81613,"name":"Portal 2 Trailer","thumbnail":"https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/81613/movie.293x165.jpg","highlight":true},
            {"id":256000001,"name":"Stream-only trailer","hls_h264":"https://video.akamai.steamstatic.com/store_trailers/620/1/hls_264_master.m3u8","highlight":false}]}}}
        """;
}

public class ManifestTests
{
    private static AppInfo LaunchOptions() => new()
    {
        Config = new AppConfig
        {
            InstallDirectory = "Portal 2",
            Launch = new Dictionary<string, LaunchEntry>
            {
                ["1"] = new() { Executable = "portal2.sh", Config = new LaunchConfig { OperatingSystemList = "linux" } },
                ["0"] = new() { Executable = "portal2.exe", Arguments = "-game portal2", Type = "default", Config = new LaunchConfig { OperatingSystemList = "windows" } },
                ["2"] = new() { Executable = "bin/win64/editor.exe", Description = "Editor", Type = "option1" },
                ["3"] = new() { Executable = "beta.exe", Config = new LaunchConfig { BetaKey = "beta" } },
            },
        },
    };

    [Fact]
    public void TheManifestCarriesTheStoreDetailsAndTheAppId()
    {
        var details = System.Text.Json.JsonSerializer.Deserialize(SteamLibraryClientTests.StoreDetails, SteamJsonContext.Default.DictionaryStringSteamAppDetailsEntry)!["620"].Data;
        var redistributable = Guid.NewGuid();
        var gameId = Guid.NewGuid();

        var game = SteamGameManifest.Build(new SteamManifestSource(620, "Fallback", "1234", gameId, details, LaunchOptions(), [(redistributable, "DirectX")]));

        Assert.Equal(gameId, game.Id);
        Assert.Equal("Portal 2", game.Title);
        Assert.Equal("1234", game.Version);
        Assert.Equal("Portal 2", game.DirectoryName);
        Assert.Equal("The \"Perpetual Testing Initiative\" continues .", game.Description);
        Assert.Equal(new DateTime(2011, 4, 18, 0, 0, 0, DateTimeKind.Utc), game.ReleasedOn);
        Assert.True(game.Singleplayer);
        Assert.Equal(["Valve"], game.Developers.Select(company => company.Name));
        Assert.Equal(["Action", "Adventure"], game.Genres.Select(genre => genre.Name));
        Assert.Equal("620", Assert.Single(game.CustomFields, field => field.Name == "AppId").Value);
        Assert.Equal("620", Assert.Single(game.ExternalIds, external => external.Provider == "Steam").ExternalId);
        Assert.Equal(redistributable, Assert.Single(game.Redistributables).Id);
    }

    [Fact]
    public void WindowsLaunchOptionsBecomePlayActions()
    {
        var actions = SteamGameManifest.Actions(LaunchOptions(), "Portal 2");

        Assert.Collection(actions,
            primary =>
            {
                Assert.Equal("Portal 2", primary.Name);
                Assert.Equal("portal2.exe", primary.Path);
                Assert.Equal("-game portal2", primary.Arguments);
                Assert.Equal("{InstallDir}", primary.WorkingDirectory);
                Assert.Equal(ActionType.Primary, primary.Type);
            },
            editor =>
            {
                Assert.Equal("Editor", editor.Name);
                Assert.Equal(@"bin\win64\editor.exe", editor.Path);
                Assert.Equal(@"{InstallDir}\bin\win64", editor.WorkingDirectory);
                Assert.Equal(ActionType.Secondary, editor.Type);
            });
    }

    [Fact]
    public void AGameWithoutAStorePageStillHasATitleAndItsAppId()
    {
        var game = SteamGameManifest.Build(new SteamManifestSource(220, "Half-Life 2: Lost/Coast?", "1", null, null, null, []));

        Assert.Equal("Half-Life 2: Lost/Coast?", game.Title);
        Assert.Equal("Half-Life 2 LostCoast", game.DirectoryName);
        Assert.NotEqual(Guid.Empty, game.Id);
        Assert.Empty(game.Actions);
        Assert.Equal("220", Assert.Single(game.CustomFields).Value);
    }

    [Fact]
    public void StableIdsDoNotChange()
    {
        var gameId = Guid.NewGuid();

        Assert.Equal(SteamGameManifest.StableId(gameId, "media", MediaType.Cover), SteamGameManifest.StableId(gameId, "media", MediaType.Cover));
        Assert.NotEqual(SteamGameManifest.StableId(gameId, "media", MediaType.Cover), SteamGameManifest.StableId(gameId, "media", MediaType.Logo));
    }

    [Fact]
    public void ThePackageScriptIsValidPowerShellAndNamesTheApp()
    {
        var script = PackageScript.Compose(620, "someone");

        Parser.ParseInput(script, out _, out var errors);

        Assert.Empty(errors);
        Assert.Contains("Update-SteamPackage -AppId $AppId -Username 'someone'", script);
        Assert.Contains("'620'", script);
        Assert.Contains("'AppId'", script);
    }

    [Fact]
    public void ThePackageScriptFollowsABranch()
    {
        var script = PackageScript.Compose(620, "someone", "previous_version");

        Parser.ParseInput(script, out _, out var errors);

        Assert.Empty(errors);
        Assert.Contains("-Username 'someone' -Branch 'previous_version'", script);
        Assert.DoesNotContain("BranchPassword", script);
        Assert.DoesNotContain("-Branch", PackageScript.Compose(620, "someone", "public"));
    }

    [Theory]
    [InlineData("x'; Remove-Item C:\\ -Recurse; '", null)]
    [InlineData("beta", "pass'word")]
    [InlineData("beta", "pass word")]
    public void ThePackageScriptRefusesABranchThatCouldBreakOutOfIt(string branch, string? password)
        => Assert.Throws<ArgumentException>(() => PackageScript.Compose(620, "someone", branch, password));

    [Fact]
    public void ThePackageScriptRefusesAUsernameThatCouldBreakOutOfIt()
        => Assert.Throws<ArgumentException>(() => PackageScript.Compose(620, "x'; Remove-Item C:\\ -Recurse; '"));
}

public class ImportExecutorTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task AnImportPackagesTheGameWithItsArtworkRedistributablesAndPackageScript()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        var redistributable = new RedistributableInfo { Id = Guid.NewGuid(), Name = "DirectX" };

        settings.Save(settings.Current with { Redistributables = [redistributable.Id] });

        var importer = new RecordingImporter();
        Sdk.Game? manifest = null;
        string[] entries = [];
        string[] archived = [];
        string? script = null;

        importer.Inspect = path =>
        {
            using var package = ZipFile.OpenRead(path);

            entries = package.Entries.Select(entry => entry.FullName).ToArray();

            using (var reader = new StreamReader(package.GetEntry(ManifestHelper.ManifestFilename)!.Open()))
                manifest = ManifestHelper.Deserialize<Sdk.Game>(reader.ReadToEnd());

            using (var archive = new ZipArchive(package.GetEntry($"Archives/{manifest.Archives.Single().Id}")!.Open()))
                archived = archive.Entries.Select(entry => entry.FullName).Order().ToArray();

            using (var reader = new StreamReader(package.GetEntry($"Scripts/{manifest.Scripts.Single().Id}")!.Open()))
                script = reader.ReadToEnd();
        };

        var updater = new FakeUpdater(_directory.Path);
        var imports = new SteamImportMapStore(_directory.PluginPaths);
        var executor = Executor(settings, updater, importer, imports, new FixedRedistributables([redistributable]));
        var reporter = new RecordingReporter();

        var job = Job(includePackageScript: true);
        var outcome = await executor.ExecuteAsync(job, reporter, CancellationToken.None);

        Assert.Equal(importer.RecordId, outcome.GameId);
        Assert.Equal("1234", outcome.Version);
        Assert.Equal("1234", reporter.BuildId);
        Assert.Equal("Portal 2", reporter.Title);

        // Downloaded where the package script will update it
        Assert.Equal(updater.PackageDirectory(620), updater.Directory);

        Assert.NotNull(manifest);
        Assert.Equal("620", manifest.CustomFields.Single(field => field.Name == "AppId").Value);
        Assert.Equal(redistributable.Id, manifest.Redistributables.Single().Id);
        Assert.Equal(ScriptType.Package, manifest.Scripts.Single().Type);
        Assert.Contains("Update-SteamPackage", script);
        Assert.Equal(["bin/game.exe", "game.dat"], archived);

        // The trailer Steam still has an MP4 of, then the screenshots, then the artwork and the
        // library's icon, each created after the one before so the server lists them in that order
        Assert.Equal(
            [MediaType.Video, MediaType.Screenshot, MediaType.Screenshot, MediaType.Cover, MediaType.Background, MediaType.Logo, MediaType.Grid, MediaType.Icon],
            manifest.Media.Select(media => media.Type).ToArray());
        Assert.Equal(manifest.Media.OrderBy(media => media.CreatedOn).Select(media => media.Id), manifest.Media.Select(media => media.Id));
        var trailer = manifest.Media.First();

        Assert.Equal("Portal 2 Trailer", trailer.Name);
        Assert.Equal("video/mp4", trailer.MimeType);
        Assert.EndsWith("/81613/movie_max.mp4", trailer.SourceUrl);
        Assert.All(manifest.Media, media => Assert.Contains($"Media/{media.Id}", entries));
        Assert.Contains(reporter.Warnings, warning => warning.Contains("only on Steam as streams"));

        Assert.Equal(importer.RecordId, imports.Get(620)!.GameId);

        // The import's own scratch directory is gone; the package directory stays for the script
        Assert.False(Directory.Exists(Path.Combine(settings.WorkDirectory, job.Id.ToString("N"))));
        Assert.True(Directory.Exists(updater.PackageDirectory(620)));
    }

    [Fact]
    public async Task WithoutAPackageScriptTheDownloadIsNotKept()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        var importer = new RecordingImporter();
        var scripts = -1;

        importer.Inspect = path =>
        {
            using var package = ZipFile.OpenRead(path);
            using var reader = new StreamReader(package.GetEntry(ManifestHelper.ManifestFilename)!.Open());

            scripts = ManifestHelper.Deserialize<Sdk.Game>(reader.ReadToEnd()).Scripts.Count;
        };

        var updater = new FakeUpdater(_directory.Path);
        var job = Job(includePackageScript: false);

        await Executor(settings, updater, importer).ExecuteAsync(job, new RecordingReporter(), CancellationToken.None);

        Assert.Equal(0, scripts);
        Assert.StartsWith(Path.Combine(settings.WorkDirectory, job.Id.ToString("N")), updater.Directory);
        Assert.False(Directory.Exists(updater.Directory));
        Assert.False(Directory.Exists(updater.PackageDirectory(620)));
    }

    [Fact]
    public async Task ImportingAGameAgainUpdatesTheGameItBecame()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        var games = new FakeGames();
        var existing = new GameInfo { Id = Guid.NewGuid(), Title = "Portal 2" };

        games.Games.Add((existing, "620"));

        Guid? id = null;
        var importer = new RecordingImporter
        {
            Inspect = path =>
            {
                using var package = ZipFile.OpenRead(path);
                using var reader = new StreamReader(package.GetEntry(ManifestHelper.ManifestFilename)!.Open());

                id = ManifestHelper.Deserialize<Sdk.Game>(reader.ReadToEnd()).Id;
            },
        };

        await Executor(settings, new FakeUpdater(_directory.Path), importer, games: games)
            .ExecuteAsync(Job(includePackageScript: false), new RecordingReporter(), CancellationToken.None);

        Assert.Equal(existing.Id, id);
    }

    [Fact]
    public async Task AGameWithoutAWindowsVersionIsRefused()
    {
        var store = new FakeHttpHandler(request => request.RequestUri!.AbsolutePath.Contains("appdetails")
            ? FakeHttpHandler.Json("""{"620":{"success":true,"data":{"name":"Portal 2","platforms":{"windows":false,"mac":true,"linux":true}}}}""")
            : FakeHttpHandler.Image());

        var executor = Executor(new SteamSettingsStore(_directory.PluginPaths), new FakeUpdater(_directory.Path), new RecordingImporter(), handler: store);

        var exception = await Assert.ThrowsAsync<SteamImportException>(
            () => executor.ExecuteAsync(Job(includePackageScript: false), new RecordingReporter(), CancellationToken.None));

        Assert.Contains("no Windows version", exception.Message);
    }

    [Fact]
    public async Task ABranchIsDownloadedAndItsPackageScriptFollowsIt()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        string? script = null;

        var importer = new RecordingImporter
        {
            Inspect = path =>
            {
                using var package = ZipFile.OpenRead(path);
                using var reader = new StreamReader(package.GetEntry(ManifestHelper.ManifestFilename)!.Open());

                var manifest = ManifestHelper.Deserialize<Sdk.Game>(reader.ReadToEnd());

                using var scriptReader = new StreamReader(package.GetEntry($"Scripts/{manifest.Scripts.Single().Id}")!.Open());

                script = scriptReader.ReadToEnd();
            },
        };

        var updater = new FakeUpdater(_directory.Path);
        var build = new SteamBuildChoice { Branch = "previous_version", BranchPassword = "secret", Version = "1200" };

        await Executor(settings, updater, importer).ExecuteAsync(Job(includePackageScript: true, build), new RecordingReporter(), CancellationToken.None);

        Assert.Equal("previous_version", updater.Branch);
        Assert.Equal("secret", updater.BranchPassword);

        // Kept apart from the current release's download, so neither has to switch branch
        Assert.Equal(updater.PackageDirectory(620, "previous_version"), updater.Directory);
        Assert.Contains("-Branch 'previous_version' -BranchPassword 'secret'", script);
    }

    [Fact]
    public async Task ABuildPinnedToManifestsIsDownloadedByDepotAndGetsNoPackageScript()
    {
        var settings = new SteamSettingsStore(_directory.PluginPaths);
        var scripts = -1;
        string? version = null;

        var importer = new RecordingImporter
        {
            Inspect = path =>
            {
                using var package = ZipFile.OpenRead(path);
                using var reader = new StreamReader(package.GetEntry(ManifestHelper.ManifestFilename)!.Open());

                var manifest = ManifestHelper.Deserialize<Sdk.Game>(reader.ReadToEnd());

                scripts = manifest.Scripts.Count;
                version = manifest.Archives.Single().Version;
            },
        };

        var updater = new FakeUpdater(_directory.Path);
        var reporter = new RecordingReporter();
        var build = new SteamBuildChoice { Manifests = new() { [621] = 1234567890123UL }, Version = "1.0.4" };

        var outcome = await Executor(settings, updater, importer, imports: new SteamImportMapStore(_directory.PluginPaths))
            .ExecuteAsync(Job(includePackageScript: true, build), reporter, CancellationToken.None);

        Assert.Equal(1234567890123UL, updater.Manifests![621]);
        Assert.Null(updater.Branch);
        Assert.Equal("1.0.4", outcome.Version);
        Assert.Equal("1.0.4", version);
        Assert.Equal(0, scripts);
        Assert.Contains(reporter.Warnings, warning => warning.Contains("no package script"));

        // Downloaded for this import alone, and gone afterwards
        Assert.StartsWith(settings.WorkDirectory, updater.Directory);
        Assert.False(Directory.Exists(updater.Directory));
    }

    private SteamImportExecutor Executor(
        SteamSettingsStore settings,
        ISteamContentUpdater updater,
        IPackageImporter importer,
        SteamImportMapStore? imports = null,
        IRedistributableProvider? redistributables = null,
        IGameProvider? games = null,
        FakeHttpHandler? handler = null)
    {
        handler ??= new FakeHttpHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;

            if (path.Contains("appdetails"))
                return FakeHttpHandler.Json(SteamLibraryClientTests.StoreDetails);

            // Steam serves no MP4 of its newest trailers, and the store answers for a missing file
            // with a page
            if (path.EndsWith("library_600x900_2x.jpg") || path.Contains("/256000001/"))
                return FakeHttpHandler.Image("text/html");

            return FakeHttpHandler.Image(path.EndsWith(".mp4") ? "video/mp4" : path.EndsWith(".png") ? "image/png" : "image/jpeg");
        });

        var client = new SteamLibraryClient(new HttpClient(handler));

        return new SteamImportExecutor(
            client,
            new FakeAppInfo(),
            updater,
            new SteamArtwork(client),
            settings,
            imports ?? new SteamImportMapStore(_directory.PluginPaths),
            importer,
            redistributables ?? new FixedRedistributables([]),
            games ?? new FakeGames(),
            NullLogger<SteamImportExecutor>.Instance);
    }

    private static SteamImportJobSnapshot Job(bool includePackageScript, SteamBuildChoice? build = null) => new()
    {
        Build = build,
        Id = Guid.NewGuid(),
        AppId = 620,
        Title = "Portal 2",
        Username = "someone",
        IncludePackageScript = includePackageScript,
        IconUrl = "https://media.steampowered.com/steamcommunity/public/images/apps/620/abc.jpg",
    };

    /// <summary>Writes a small game where SteamCMD would have, with its install record beside it.</summary>
    private sealed class FakeUpdater(string root) : ISteamContentUpdater
    {
        public string? Directory { get; private set; }

        public string? Branch { get; private set; }
        public string? BranchPassword { get; private set; }
        public IReadOnlyDictionary<uint, ulong>? Manifests { get; private set; }

        public string PackageDirectory(uint appId, string? branch = null)
            => Path.Combine(root, "packages", branch is null ? appId.ToString() : $"{appId}-{branch}");

        public Task<SteamContent> DownloadManifestsAsync(uint appId, string? username, IReadOnlyDictionary<uint, ulong> manifests, string version, string directory, IProgress<SteamAppDownloadProgress>? progress, CancellationToken cancellationToken, ILogger? output = null)
        {
            Manifests = manifests;

            var content = Write(directory);

            return Task.FromResult(new SteamContent(content, version));
        }

        public Task<SteamContent> UpdateAsync(uint appId, string? username, string directory, bool validate, IProgress<SteamAppDownloadProgress>? progress, CancellationToken cancellationToken, ILogger? output = null, string? branch = null, string? branchPassword = null)
        {
            Branch = branch;
            BranchPassword = branchPassword;

            var content = Write(directory);

            progress?.Report(new SteamAppDownloadProgress(0.5, 50, 100, "downloading"));

            return Task.FromResult(new SteamContent(content, "1234"));
        }

        private string Write(string directory)
        {
            Directory = directory;

            var content = Path.Combine(directory, "content");

            System.IO.Directory.CreateDirectory(Path.Combine(content, "bin"));
            System.IO.Directory.CreateDirectory(Path.Combine(directory, "state"));
            File.WriteAllText(Path.Combine(content, "game.dat"), "data");
            File.WriteAllText(Path.Combine(content, "bin", "game.exe"), "exe");

            return content;
        }
    }

    private sealed class FakeAppInfo : ISteamWebApiService
    {
        public Task<AppInfo> GetAppInfo(uint appId) => Task.FromResult(new AppInfo
        {
            Config = new AppConfig { Launch = new() { ["0"] = new LaunchEntry { Executable = "bin/game.exe" } } },
        });

        public Task<IEnumerable<LANCommander.Steam.GameSearchResult>> SearchGamesAsync(string keyword) => throw new NotSupportedException();
    }

    private sealed class RecordingReporter : ISteamImportReporter
    {
        public string? BuildId { get; private set; }
        public string? Title { get; private set; }
        public List<string> Warnings { get; } = [];

        public void Stage(SteamImportStage stage, string? message = null) { }
        public void Progress(long completed, long total, string? message = null) { }
        public void Build(string buildId) => BuildId = buildId;
        public void Identified(string title) => Title = title;
        public void Warning(string warning) => Warnings.Add(warning);
    }
}

public class ImportStateTests : IDisposable
{
    private readonly TempDirectory _directory = new();

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void SavingTheSteamCmdPathKeepsTheImportSettings()
    {
        var store = new SteamSettingsStore(_directory.PluginPaths);
        var redistributable = Guid.NewGuid();

        store.Save(store.Current with { Redistributables = [redistributable], IncludePackageScript = false });
        store.Save(store.Current with { SteamCmdPath = "steamcmd" });

        var reloaded = new SteamSettingsStore(_directory.PluginPaths).Current;

        Assert.Equal([redistributable], reloaded.Redistributables);
        Assert.False(reloaded.IncludePackageScript);
        Assert.Equal("steamcmd", reloaded.SteamCmdPath);
    }

    [Fact]
    public void AGameCannotBeQueuedTwice()
    {
        var jobs = new SteamImportJobService(_directory.PluginPaths, NullLogger<SteamImportJobService>.Instance);
        var request = new SteamImportRequest(620, "Portal 2", "someone", null, true);

        jobs.Enqueue(request);

        Assert.Throws<InvalidOperationException>(() => jobs.Enqueue(request));
    }

    [Fact]
    public void AnImportTheServerStoppedComesBackAsFailed()
    {
        var jobs = new SteamImportJobService(_directory.PluginPaths, NullLogger<SteamImportJobService>.Instance);
        var job = jobs.Enqueue(new SteamImportRequest(620, "Portal 2", "someone", null, true));

        Assert.NotNull(jobs.TryStart(job.Id, CancellationToken.None));

        var restored = new SteamImportJobService(_directory.PluginPaths, NullLogger<SteamImportJobService>.Instance).Get(job.Id);

        Assert.Equal(SteamImportStage.Failed, restored!.Stage);
        Assert.True(restored.IncludePackageScript);
    }
}
