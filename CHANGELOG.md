# Changelog

Each release's section is packed into the plugin as its release notes, which the server shows after it updates the plugin and under **Release notes** on the Plugins page.

## 2.2.4

- **Separate sign-in folders for each account.** SteamCMD's cached credentials are now kept in a folder for each account under the plugin's data directory.
- **Fixed reading libraries on Linux and Docker.** SteamCMD on Linux colours its output, which hid every game's details from the plugin, so libraries came up empty with no progress. The colour codes are now stripped.
- **Reads the games Steam won't describe anonymously.** Steam denies an anonymous session the details of many games, so they were left out of the library and had no builds to pick from. Those are now read as the account that owns them.
- **Explains a SteamCMD folder owned by another user.** SteamCMD run as root keeps no sign-in when its folder belongs to another user, as a Docker volume owned by the host's user does. Signing in and reading a library now say so, with the command that fixes it, before Steam asks for a confirmation that would be lost.
- **Imports survive a dropped download.** When Steam drops the connection while downloading a trailer or image, the download is retried, and media that still fails is left out instead of failing the import. A lost connection is now reported as one rather than as a problem writing the game files.

## 2.2.3

- **Fixed sign-in for Linux and Docker.** Changed SteamCMD cached credentials to store under the plugin's data directory.
- **Expanded sign-in error reporting.** Errors reported from SteamCMD are now better reported in the plugin for sign-in.
- **Steam Guard codes.** Added support to take a Steam Guard confirmation code. This code is not needed if the login is approved in the Steam Guard app.

## 2.2.2

- **Import a specific build.** Imports from a Steam library can now manually specify the branch or build that gets imported to LANCommander.
- **Fewer lost sign-ins.** Only one SteamCMD session at a time signs in as each account, since two
  at once can spoil the sign-in SteamCMD keeps. Library details are read anonymously, so a long
  read doesn't hold up an import, and the library says when it is waiting for one.

## 2.2.1

- **Import games from your Steam library.** Games can now be imported directly from an authenticated Steam account, with a full interface to browse account libraries.

## 2.2.0-beta.1

- First release: SteamCMD sign-in profiles, the SteamCMD and Steam store cmdlets for scripts, and
  the Steam store as a media source for covers, backgrounds, logos, grids, screenshots, trailers
  and manuals.
