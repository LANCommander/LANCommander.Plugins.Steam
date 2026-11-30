using System.Text.RegularExpressions;

namespace LANCommander.Steam.Services;

/// <summary>Makes SteamCMD's output readable as plain text.</summary>
public static partial class SteamCmdOutput
{
    /// <summary>
    /// The line without the terminal colour codes SteamCMD puts in its output on Linux, such as the
    /// <c>ESC[0m</c> before every <c>AppID :</c>, which would otherwise hide it from anything looking
    /// for the start of a line.
    /// </summary>
    public static string Clean(string line)
        => line.IndexOf('\u001b') < 0 ? line : Escape().Replace(line, string.Empty);

    // CSI sequences (colours, cursor moves), and any other two-character escape
    [GeneratedRegex(@"\u001b(?:\[[0-?]*[ -/]*[@-~]|[@-Z\\-_])")]
    private static partial Regex Escape();
}
