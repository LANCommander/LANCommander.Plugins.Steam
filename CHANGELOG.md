# Changelog

Each release's section is packed into the plugin as its release notes, which the server shows after it updates the plugin and under **Release notes** on the Plugins page.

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
