using System.Globalization;
using System.Text.RegularExpressions;

namespace LANCommander.Plugins.Steam.Packaging;

/// <summary>Writes the package script an imported game can be given, which updates it from Steam.</summary>
public static partial class PackageScript
{
    public const string Name = "Update from Steam";

    /// <param name="appId">The game's Steam app id, used when the game's custom field is gone.</param>
    /// <param name="username">The SteamCMD profile to download with, or null for the anonymous account.</param>
    public static string Compose(uint appId, string? username)
    {
        if (username is not null && !Username().IsMatch(username))
            throw new ArgumentException("Invalid username", nameof(username));

        var id = appId.ToString(CultureInfo.InvariantCulture);
        var account = string.IsNullOrWhiteSpace(username) ? string.Empty : $" -Username '{username}'";

        return $$"""
            # Added by the LANCommander Steam plugin when the game was imported.
            # Brings the game up to date from Steam and hands the server its files to archive as a new
            # version. When Steam has no newer build, nothing is returned and no archive is made.

            $AppId = ($Game.CustomFields | Where-Object { $_.Name -eq '{{SteamGameManifest.AppIdField}}' } | Select-Object -First 1).Value

            if (-not $AppId) { $AppId = '{{id}}' }

            $CurrentVersion = $Game.Archives | Sort-Object -Property CreatedOn -Descending | Select-Object -First 1 -ExpandProperty Version

            Update-SteamPackage -AppId $AppId{{account}} -CurrentVersion $CurrentVersion

            """;
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_]+$")]
    private static partial Regex Username();
}
