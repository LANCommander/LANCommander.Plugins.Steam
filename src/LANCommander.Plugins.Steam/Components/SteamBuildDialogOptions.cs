using LANCommander.Plugins.Steam.Jobs;

namespace LANCommander.Plugins.Steam.Components;

/// <summary>The game whose build <see cref="SteamBuildDialog"/> picks, and the build picked so far.</summary>
/// <param name="Username">The account that owns the game, which can read what an anonymous session is denied.</param>
public sealed record SteamBuildDialogOptions(uint AppId, string Title, SteamBuildChoice? Current, string? Username = null);
