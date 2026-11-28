using LANCommander.Plugins.Steam.Jobs;

namespace LANCommander.Plugins.Steam.Components;

/// <summary>The game whose build <see cref="SteamBuildDialog"/> picks, and the build picked so far.</summary>
public sealed record SteamBuildDialogOptions(uint AppId, string Title, SteamBuildChoice? Current);
