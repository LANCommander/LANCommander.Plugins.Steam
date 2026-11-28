namespace LANCommander.Steam.Enums;

public enum SteamCmdStatus
{
    InvalidUsername,
    InvalidPassword,
    PathNotConfigured,
    ExecutableNotFound,
    InstallDirectoryNotFound,
    Success,
    Error,
    UnknownError,

    /// <summary>Steam wants a Steam Guard code, or the one given was wrong.</summary>
    SteamGuardRequired,

    /// <summary>Steam accepted the sign-in, but SteamCMD did not keep it for the next session.</summary>
    SignInNotKept,
}