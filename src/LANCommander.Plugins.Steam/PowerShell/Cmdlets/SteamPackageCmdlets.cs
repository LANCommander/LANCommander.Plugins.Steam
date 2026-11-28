using System.Management.Automation;
using LANCommander.Plugins.Steam.Packaging;
using LANCommander.SDK.Models;
using LANCommander.Steam.Services;

namespace LANCommander.Plugins.Steam.PowerShell.Cmdlets;

/// <summary>
/// Brings a game's files up to date from Steam and returns them as a package, for a game's
/// package script.
/// </summary>
/// <remarks>
/// The files are kept in the plugin's work directory between runs, so each run downloads only what
/// changed. When the build Steam has is the one <c>-CurrentVersion</c> names, nothing is returned,
/// and the server makes no new archive.
/// </remarks>
[Cmdlet(VerbsData.Update, "SteamPackage")]
[OutputType(typeof(Package))]
public class UpdateSteamPackageCmdlet : SteamCmdlet
{
    [Parameter(Mandatory = true, Position = 0, HelpMessage = "The Steam application ID to package.")]
    public uint AppId { get; set; }

    [Parameter(Mandatory = false, HelpMessage = "The SteamCMD profile to download with. If omitted, the anonymous account is used.")]
    public string? Username { get; set; }

    [Parameter(Mandatory = false, HelpMessage = "The branch to follow, such as previous_version. If omitted, the current release is.")]
    public string? Branch { get; set; }

    [Parameter(Mandatory = false, HelpMessage = "The branch's password, when it has one.")]
    public string? BranchPassword { get; set; }

    [Parameter(Mandatory = false, HelpMessage = "The build the game's latest archive holds. Nothing is returned when Steam has no newer one.")]
    public string? CurrentVersion { get; set; }

    [Parameter(Mandatory = false, HelpMessage = "The directory to keep the game's files in. Defaults to the plugin's work directory.")]
    public string? Directory { get; set; }

    [Parameter(HelpMessage = "Check every file against Steam's manifest, not only those that changed.")]
    public SwitchParameter Validate { get; set; }

    [Parameter(HelpMessage = "Return a package even when the build has not changed.")]
    public SwitchParameter Force { get; set; }

    protected override async Task ProcessRecordAsync(CancellationToken cancellationToken)
    {
        var updater = SteamScriptServices.Get<ISteamContentUpdater>();
        var directory = string.IsNullOrWhiteSpace(Directory) ? updater.PackageDirectory(AppId, Branch) : Directory;

        SteamContent content;

        try
        {
            content = await updater.UpdateAsync(
                AppId,
                Username,
                directory,
                Validate.IsPresent,
                new SynchronousProgress<SteamAppDownloadProgress>(update => WriteProgress(
                    new ProgressRecord(0, $"Updating Steam app {AppId}", string.IsNullOrWhiteSpace(update.Message) ? "Working" : update.Message)
                    {
                        PercentComplete = update.Fraction is { } fraction ? (int)(fraction * 100) : -1,
                    })),
                cancellationToken,
                HostLogger<SteamContentUpdater>(),
                Branch,
                BranchPassword);
        }
        catch (Exception exception) when (exception is SteamAppDownloadException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            WriteError(exception, "UpdateSteamPackageError", AppId);

            return;
        }

        if (!Force.IsPresent && string.Equals(content.BuildId, CurrentVersion?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            WriteWarning($"Steam app {AppId} is still at build {content.BuildId}; there is nothing new to package.");

            return;
        }

        WriteObject(new Package
        {
            Path = content.ContentDirectory,
            Version = content.BuildId,
            Changelog = string.IsNullOrWhiteSpace(CurrentVersion)
                ? $"Steam build {content.BuildId}."
                : $"Steam build {content.BuildId}, updated from build {CurrentVersion.Trim()}.",
        });
    }
}
