using Microsoft.Extensions.Configuration;

namespace LANCommander.Plugins.Steam.Storage;

/// <summary>Holds the plugin's settings and persists them.</summary>
/// <remarks>
/// Until the plugin has saved settings of its own, it starts from the SteamCMD path in the server's
/// settings (<c>Steam:Path</c>), where the server kept it before SteamCMD moved into this plugin.
/// </remarks>
public sealed class SteamSettingsStore
{
    private readonly SteamPluginPaths _paths;
    private readonly IConfiguration? _configuration;
    private readonly Lock _lock = new();
    private SteamPluginSettings? _settings;

    public SteamSettingsStore(SteamPluginPaths paths, IConfiguration? configuration = null)
    {
        _paths = paths;
        _configuration = configuration;
    }

    public SteamPluginSettings Current
    {
        get
        {
            lock (_lock)
                return _settings ??= JsonFile.Read(_paths.Settings, SteamJsonContext.Default.SteamPluginSettings)
                                     ?? FromHost();
        }
    }

    /// <summary>The scratch directory imports should use.</summary>
    public string WorkDirectory
        => string.IsNullOrWhiteSpace(Current.WorkDirectory) ? _paths.DefaultWork : Current.WorkDirectory;

    /// <summary>Raised after the settings are saved.</summary>
    public event Action? Changed;

    public void Save(SteamPluginSettings settings)
    {
        var normalized = settings with
        {
            SteamCmdPath = string.IsNullOrWhiteSpace(settings.SteamCmdPath) ? null : settings.SteamCmdPath.Trim(),
            WorkDirectory = string.IsNullOrWhiteSpace(settings.WorkDirectory) ? null : settings.WorkDirectory.Trim(),
            MaxConcurrentImports = Math.Clamp(settings.MaxConcurrentImports, 1, 8),
            Redistributables = (settings.Redistributables ?? []).Where(id => id != Guid.Empty).Distinct().ToList(),
        };

        lock (_lock)
        {
            JsonFile.Write(_paths.Settings, normalized, SteamJsonContext.Default.SteamPluginSettings);

            _settings = normalized;
        }

        Changed?.Invoke();
    }

    private SteamPluginSettings FromHost()
    {
        var path = _configuration?["Steam:Path"];

        return new SteamPluginSettings { SteamCmdPath = string.IsNullOrWhiteSpace(path) ? null : path };
    }
}
