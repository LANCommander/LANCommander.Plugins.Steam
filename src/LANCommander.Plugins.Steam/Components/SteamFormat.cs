using LANCommander.Plugins.Steam.Jobs;

namespace LANCommander.Plugins.Steam.Components;

/// <summary>Formatting shared by the plugin's pages.</summary>
internal static class SteamFormat
{
    public static string Bytes(double bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var unit = 0;

        while (bytes >= 1024 && unit < units.Length - 1)
        {
            bytes /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes:N0} {units[unit]}" : $"{bytes:N1} {units[unit]}";
    }

    public static string Duration(TimeSpan span)
        => span.TotalHours >= 1 ? $"{(int)span.TotalHours}h {span.Minutes}m"
            : span.TotalMinutes >= 1 ? $"{span.Minutes}m {span.Seconds}s"
            : $"{Math.Max(1, span.Seconds)}s";

    /// <summary>How long ago, e.g. <c>5 minutes ago</c>.</summary>
    public static string Ago(DateTimeOffset when)
    {
        var span = DateTimeOffset.UtcNow - when;

        return span.TotalMinutes < 1 ? "just now"
            : span.TotalHours < 1 ? Plural((int)span.TotalMinutes, "minute")
            : span.TotalDays < 1 ? Plural((int)span.TotalHours, "hour")
            : Plural((int)span.TotalDays, "day");

        static string Plural(int count, string unit) => count == 1 ? $"1 {unit} ago" : $"{count} {unit}s ago";
    }

    public static string StageLabel(SteamImportStage stage) => stage switch
    {
        SteamImportStage.Resolving => "Looking up",
        _ => stage.ToString(),
    };
}
