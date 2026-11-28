using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;

namespace LANCommander.Plugins.Steam.ImportSources;

/// <summary>Offers the Steam library in the server's import dialog, beside Upload and Local File.</summary>
public sealed class SteamImportSource : IImportSourceExtension
{
    public string Id => $"{SteamPlugin.PluginId}.library";

    public string Name => "Steam";

    public IReadOnlyCollection<ManifestType> SupportedTypes { get; } = [ManifestType.Game];

    public Type Component => typeof(SteamImportPanel);
}

/// <summary>What the import dialog says once games are handed to the import worker.</summary>
internal static class SteamImportPanelMessages
{
    /// <param name="title">The game's title, when one was picked.</param>
    /// <param name="queued">How many were queued.</param>
    /// <param name="skipped">The titles of those already being imported.</param>
    public static IReadOnlyList<string> Describe(string? title, int queued, IReadOnlyList<string> skipped)
    {
        var messages = new List<string>();

        if (queued > 0)
            messages.Add(
                (queued == 1 && title is not null ? $"{title} is" : queued == 1 ? "1 game is" : $"{queued} games are")
                + " downloading from Steam in the background and will appear in the library when done. Follow progress under Steam, on the Imports tab.");

        if (skipped.Count > 0)
            messages.Add($"Already being imported, so not queued again: {string.Join(", ", skipped)}.");

        return messages;
    }
}
