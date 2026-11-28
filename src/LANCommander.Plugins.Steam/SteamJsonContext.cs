using System.Text.Json.Serialization;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.Jobs;
using LANCommander.Plugins.Steam.Storage;
using LANCommander.Steam.Models;

namespace LANCommander.Plugins.Steam;

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(SteamPluginSettings))]
[JsonSerializable(typeof(List<SteamCmdProfile>))]
[JsonSerializable(typeof(Dictionary<string, SteamImportRecord>))]
[JsonSerializable(typeof(List<SteamImportJobSnapshot>))]
[JsonSerializable(typeof(SteamAccountLibrary))]
[JsonSerializable(typeof(Dictionary<string, SteamCachedApp>))]
[JsonSerializable(typeof(Dictionary<string, SteamAppDetailsEntry>))]
internal sealed partial class SteamJsonContext : JsonSerializerContext;
