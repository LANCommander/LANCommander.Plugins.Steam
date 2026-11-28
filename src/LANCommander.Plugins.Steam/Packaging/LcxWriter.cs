using System.IO.Compression;
using LANCommander.SDK.Helpers;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Plugins.Steam.Packaging;

/// <summary>A file to carry as a game's media, such as its cover.</summary>
/// <param name="Record">The media record.</param>
/// <param name="Path">The file, on disk since trailers run to hundreds of megabytes.</param>
public sealed record LcxMedia(Sdk.Media Record, string Path);

/// <summary>A script to carry, with its contents.</summary>
public sealed record LcxScript(Sdk.Script Record, string Contents);

/// <summary>Progress archiving a game's files.</summary>
public readonly record struct LcxProgress(int FilesCompleted, int FilesTotal, long BytesCompleted, long BytesTotal);

/// <summary>
/// Writes an <c>.lcx</c> package: a ZIP holding the manifest, the game's archive, its media and
/// its scripts, laid out as the server's importer reads them.
/// </summary>
/// <remarks>
/// <code>
/// package.lcx
/// +- Manifest.yml          exact case; the lookup is case sensitive
/// +- Archives/{Archive.Id} itself a ZIP, paths relative to the install root
/// +- Media/{Media.Id}      the file as it is
/// +- Scripts/{Script.Id}   raw PowerShell, no extension
/// </code>
/// The records are added to <paramref name="game"/> here, so the manifest names what the package
/// carries.
/// </remarks>
public static class LcxWriter
{
    /// <param name="outputPath">Where to write the package.</param>
    /// <param name="game">The manifest, which gains its archive, media and script records here.</param>
    /// <param name="contentDirectory">The game's files, or null for a package without an archive.</param>
    /// <param name="archiveVersion">The version recorded against the archive.</param>
    /// <param name="media">
    /// Media to carry, in the order the game should show them. Each is recorded as created a second
    /// after the one before, which is what the server has to go on for media it lists together, such
    /// as screenshots and videos.
    /// </param>
    /// <param name="scripts">Scripts to carry.</param>
    /// <param name="author">Recorded as the creator of each record.</param>
    /// <param name="progress">Receives how much of the game has been archived.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    public static async Task WriteAsync(
        string outputPath,
        Sdk.Game game,
        string? contentDirectory,
        string archiveVersion,
        IReadOnlyList<LcxMedia> media,
        IReadOnlyList<LcxScript> scripts,
        string author,
        IProgress<LcxProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var now = DateTime.UtcNow;

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        await using var output = File.Create(outputPath);
        using var package = new ZipArchive(output, ZipArchiveMode.Create);

        if (contentDirectory is not null)
        {
            var archiveId = Guid.NewGuid();
            var uncompressed = await WriteArchiveAsync(package, archiveId, contentDirectory, progress, cancellationToken);

            game.Archives.Add(new Sdk.Archive
            {
                Id = archiveId,
                ObjectKey = archiveId.ToString(),
                Version = archiveVersion,
                // Advisory; the server works both out again when it takes the archive in
                CompressedSize = output.Position,
                UncompressedSize = uncompressed,
                CreatedOn = now,
                CreatedBy = author,
                UpdatedOn = now,
                UpdatedBy = author,
            });
        }

        for (var index = 0; index < media.Count; index++)
        {
            var item = media[index];

            // Images and videos are compressed already
            var entry = package.CreateEntry($"Media/{item.Record.Id}", CompressionLevel.NoCompression);

            await using (var stream = entry.Open())
            await using (var source = File.OpenRead(item.Path))
                await source.CopyToAsync(stream, cancellationToken);

            item.Record.CreatedOn = now.AddSeconds(index - media.Count);
            item.Record.CreatedBy = author;
            item.Record.UpdatedOn = now;
            item.Record.UpdatedBy = author;

            game.Media.Add(item.Record);
        }

        foreach (var script in scripts)
        {
            var entry = package.CreateEntry($"Scripts/{script.Record.Id}", CompressionLevel.Optimal);

            await using (var stream = entry.Open())
            await using (var writer = new StreamWriter(stream))
                await writer.WriteAsync(script.Contents);

            script.Record.CreatedOn = now;
            script.Record.CreatedBy = author;
            script.Record.UpdatedOn = now;
            script.Record.UpdatedBy = author;

            game.Scripts.Add(script.Record);
        }

        game.CreatedOn = now;
        game.CreatedBy = author;
        game.UpdatedOn = now;
        game.UpdatedBy = author;

        var manifest = package.CreateEntry(ManifestHelper.ManifestFilename, CompressionLevel.Optimal);

        await using (var stream = manifest.Open())
        await using (var writer = new StreamWriter(stream))
            await writer.WriteAsync(ManifestHelper.Serialize(game));
    }

    /// <summary>Nests the game's files as a ZIP inside the package, returning their total size.</summary>
    private static async Task<long> WriteArchiveAsync(
        ZipArchive package,
        Guid archiveId,
        string contentDirectory,
        IProgress<LcxProgress>? progress,
        CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(contentDirectory);
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(path => new FileInfo(path)).ToList();
        var total = files.Sum(file => file.Length);
        var written = 0L;

        var entry = package.CreateEntry($"Archives/{archiveId}", CompressionLevel.Optimal);

        await using var entryStream = entry.Open();
        using var archive = new ZipArchive(entryStream, ZipArchiveMode.Create, leaveOpen: true);

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var file = files[index];
            var name = Path.GetRelativePath(root, file.FullName).Replace('\\', '/');
            var inner = archive.CreateEntry(name, CompressionLevel.Optimal);

            inner.LastWriteTime = file.LastWriteTime;

            await using (var target = inner.Open())
            await using (var source = file.OpenRead())
                await source.CopyToAsync(target, cancellationToken);

            written += file.Length;

            progress?.Report(new LcxProgress(index + 1, files.Count, written, total));
        }

        return written;
    }
}
