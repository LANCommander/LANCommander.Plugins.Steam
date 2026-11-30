using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using LANCommander.Plugins.Steam.Api;
using LANCommander.Plugins.Steam.Jobs;
using Xunit;

namespace LANCommander.Plugins.Steam.Tests;

public class DroppedConnectionTests
{
    /// <summary>A trailer whose connection resets part way through, as many times as asked.</summary>
    private sealed class ResettingHandler(int resets) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;

            var content = new StreamContent(Requests <= resets ? new ResettingStream() : new MemoryStream([1, 2, 3, 4]));

            content.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }

    private sealed class ResettingStream : MemoryStream
    {
        public ResettingStream() : base([1, 2]) { }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            => Position == 0
                ? base.ReadAsync(buffer, cancellationToken)
                : throw new HttpIOException(HttpRequestError.ResponseEnded, "Unable to read data from the transport connection: Connection reset by peer.", new IOException("reset", new SocketException((int)SocketError.ConnectionReset)));

        public override int Read(byte[] buffer, int offset, int count)
            => Position == 0 ? base.Read(buffer, offset, count) : throw new IOException("Connection reset by peer", new SocketException((int)SocketError.ConnectionReset));
    }

    [Fact]
    public async Task ADownloadWhoseConnectionResetsIsTriedAgain()
    {
        var handler = new ResettingHandler(resets: 1);
        var client = new SteamLibraryClient(new HttpClient(handler));
        var path = Path.Combine(Path.GetTempPath(), $"steam-reset-{Guid.NewGuid():N}");

        try
        {
            Assert.Equal("video/mp4", await client.DownloadAsync("https://cdn.example/movie_max.mp4", path, "video/"));
            Assert.Equal(2, handler.Requests);
            Assert.Equal([1, 2, 3, 4], await File.ReadAllBytesAsync(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ADownloadThatKeepsResettingCountsAsMissingRatherThanFailing()
    {
        var handler = new ResettingHandler(resets: int.MaxValue);
        var client = new SteamLibraryClient(new HttpClient(handler));
        var path = Path.Combine(Path.GetTempPath(), $"steam-reset-{Guid.NewGuid():N}");

        Assert.Null(await client.DownloadAsync("https://cdn.example/movie_max.mp4", path, "video/"));
        Assert.Equal(3, handler.Requests);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void ALostConnectionIsNotCalledAFileProblem()
    {
        var reset = new HttpIOException(HttpRequestError.ResponseEnded, "Unable to read data from the transport connection: Connection reset by peer.");

        Assert.StartsWith("The connection to Steam was lost", SteamImportWorker.Describe(reset));
        Assert.StartsWith("Could not write the game files", SteamImportWorker.Describe(new IOException("No space left on device")));
    }
}
