using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Steam.Services;
using Xunit;

namespace LANCommander.Plugins.Steam.Tests;

public class SteamCmdColourTests
{
    [Theory]
    [InlineData("\u001b[0mAppID : 440, change number : 41494401/41494401", "AppID : 440, change number : 41494401/41494401")]
    [InlineData("\u001b[1mapp_info_print 440", "app_info_print 440")]
    [InlineData("\u001b[0mWaiting for user info...\u001b[0mOK", "Waiting for user info...OK")]
    [InlineData("AppID : 440", "AppID : 440")]
    public void ColourCodesAreStripped(string line, string expected)
        => Assert.Equal(expected, SteamCmdOutput.Clean(line));

    [Fact]
    public async Task LinesFromLinuxSteamCmdStartAsTheySay()
    {
        // As SteamCMD on Linux prints it, piped
        const string output = "\u001b[0mWaiting for user info...\u001b[0mOK\n\u001b[1mapp_info_print 440\n\u001b[0mAppID : 440, change number : 41494401/41494401, last change : Sat Nov 28 15:16:29 2026 \n";

        var lines = new List<string>();

        await SteamAppDownloader.ReadLinesAsync(new MemoryStream(Encoding.UTF8.GetBytes(output)), lines.Add, CancellationToken.None);

        Assert.Contains(lines, line => line.StartsWith("AppID : 440", System.StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains('\u001b'));
    }
}
