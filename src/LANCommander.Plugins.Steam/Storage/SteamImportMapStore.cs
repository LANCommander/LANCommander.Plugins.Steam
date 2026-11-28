namespace LANCommander.Plugins.Steam.Storage;

/// <summary>Which LANCommander game a Steam app was last imported as.</summary>
public sealed record SteamImportRecord
{
    public uint AppId { get; init; }
    public Guid GameId { get; init; }
    public string Title { get; init; } = string.Empty;
    public string? Version { get; init; }
    public DateTimeOffset ImportedOn { get; init; }
}

/// <summary>
/// Remembers which game each Steam app was imported as, so that importing it again updates that
/// game with a new version instead of adding a second one.
/// </summary>
public sealed class SteamImportMapStore(SteamPluginPaths paths)
{
    private readonly Lock _lock = new();
    private Dictionary<string, SteamImportRecord>? _records;

    public event Action? Changed;

    public SteamImportRecord? Get(uint appId)
    {
        lock (_lock)
            return Records.GetValueOrDefault(Key(appId));
    }

    public IReadOnlyDictionary<string, SteamImportRecord> GetAll()
    {
        lock (_lock)
            return new Dictionary<string, SteamImportRecord>(Records);
    }

    public void Record(SteamImportRecord record)
    {
        lock (_lock)
        {
            Records[Key(record.AppId)] = record;

            JsonFile.Write(paths.Imports, Records, SteamJsonContext.Default.DictionaryStringSteamImportRecord);
        }

        Changed?.Invoke();
    }

    /// <summary>Forgets an app, so that importing it again adds a new game.</summary>
    public void Forget(uint appId)
    {
        lock (_lock)
        {
            if (!Records.Remove(Key(appId)))
                return;

            JsonFile.Write(paths.Imports, Records, SteamJsonContext.Default.DictionaryStringSteamImportRecord);
        }

        Changed?.Invoke();
    }

    private static string Key(uint appId) => appId.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private Dictionary<string, SteamImportRecord> Records
        => _records ??= JsonFile.Read(paths.Imports, SteamJsonContext.Default.DictionaryStringSteamImportRecord) ?? [];
}
