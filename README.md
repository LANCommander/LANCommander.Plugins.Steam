# LANCommander Steam plugin

A LANCommander server for importing games, metadata, and media from Steam.

Feature highlights:

- SteamCMD integration. Integrate with an existing SteamCMD install, or install automatically.
- Added scripting cmdlets. Adds PowerShell cmdlets for scripting to integrate directly with SteamCMD, including `Install-SteamContent`, `Connect-SteamCmd`, and `Search-SteamGames`. Useful for automatic packaging scripts.
- Steam store media grabber. Provides automatic searching of media from the Steam store including covers, backgrounds, logos, grids, screenshots, trailers, and manuals.
- Importing games. Authenticate Steam accounts and import games directly into LANCommander.
- Importing a specific build. Pick any branch the developer publishes on Steam (an earlier version, a beta), or pin each depot to an exact manifest for a build no branch is at any more.

## Layout

| Path | What it is |
| --- | --- |
| `src/LANCommander.Steam` | Drives SteamCMD and reads Steam's public store data. Moved here from the LANCommander repository, and loaded privately by the plugin. |
| `src/LANCommander.Plugins.Steam` | The server plugin: settings and profile storage, the Accounts page, the library import (queue, worker, packaging and pages), the cmdlets, and the media source. |
| `tests/` | xunit and bUnit tests, including loading the built plugin the way the server does and running the cmdlets in the SDK's script runspace. |
| `docs/Cmdlets.md` | Reference for the cmdlets. |
| `CHANGELOG.md` | What changed in each release. The section for the version being packed becomes the package's release notes, which the server shows after updating the plugin. |

## Limitations

- The cmdlets are available only to server-executed scripts.
- One SteamCMD install is shared by the whole server. Two sessions or more at once (an import and a library read) are fine, but SteamCMD can stall with more, so leave **Concurrent imports** at 1 unless you know it copes.
- Imported game files come directly from Steam, which usually still need Steam (and the account that owns them) to run. The plugin does not remove Steam's DRM.
- Only the Windows build is imported. DLC and workshop content are not.
- Steam lists only the build each branch is at now. An older build needs its depot manifest ids, e.g. from SteamDB, and the account must own the game. A build pinned to manifests gets no package script, since updating it would replace it.
- A branch password is kept in the plugin's import history, and in the package script of a game that follows the branch.
- On Linux, including Docker, SteamCMD keeps its saved sign-ins in a home of its own for each account, `Data/SteamCMD/home/<username in lowercase>` in the plugin's folder, so they survive the container being replaced. Anonymous sessions use `Data/SteamCMD/home/anonymous`. Each account gets its own home because a SteamCMD session writes its saved sign-ins back when it quits, so one running alongside a sign-in could undo it. To run SteamCMD by hand with an account's sign-in, set `HOME` to that account's folder first.
- SteamCMD run as root saves nothing, sign-ins included, when its own folder belongs to another user. The LANCommander Docker image runs the server as root, so a SteamCMD folder on a volume owned by the host's user (such as `/app/Data/Steam`) has to be given to root: `chown -R root:root /app/Data/Steam` inside the container. The plugin says so when it signs in.
- A package script's account must still be signed in to SteamCMD when the script runs; a Steam Guard prompt fails the run until the account is signed in again on the Accounts tab.
- The server makes a new archive each time a package script returns files. The script returns none when the build has not changed, which the server logs as a package script that produced nothing.

## License
MIT. See [LICENSE](LICENSE).
