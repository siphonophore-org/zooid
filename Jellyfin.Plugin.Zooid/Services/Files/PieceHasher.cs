using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Database;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Files;

/// <summary>
/// Hashes the files this server serves into piece lists, one at a time in the background, and keeps them by path, size, and time.
/// A file is hashed the first time a connection asks for its list, so a library is never hashed whole.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class PieceHasher : BackgroundService
{
    private readonly PieceListStore _store;
    private readonly ILogger<PieceHasher> _logger;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, byte> _queued = new(StringComparer.Ordinal);
    private readonly Func<Stream, CancellationToken, Task<PieceList>> _hash;

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceHasher"/> class.
    /// </summary>
    /// <param name="store">Keeps the piece lists.</param>
    /// <param name="logger">Writes log entries.</param>
    public PieceHasher(PieceListStore store, ILogger<PieceHasher> logger)
        : this(store, logger, PieceList.HashAsync)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceHasher"/> class with its own way to hash, so a test can change the file meanwhile.
    /// </summary>
    /// <param name="store">Keeps the piece lists.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="hash">Hashes an open file.</param>
    public PieceHasher(PieceListStore store, ILogger<PieceHasher> logger, Func<Stream, CancellationToken, Task<PieceList>> hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        _hash = hash;
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _logger = logger;
    }

    /// <summary>
    /// Gets a file's piece list when it is ready, and queues the file for hashing when it is not.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <returns>The list, or null while it is being made or when the file is missing.</returns>
    public PieceList? ListFor(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            return null;
        }

        var known = _store.Get(path, file.Length, file.LastWriteTimeUtc.Ticks);
        if (known is not null)
        {
            return known;
        }

        if (_queued.TryAdd(path, 0))
        {
            _queue.Writer.TryWrite(path);
        }

        return null;
    }

    /// <summary>
    /// Hashes a file now and keeps its list, unless the file changed while it was read.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <param name="cancellationToken">Cancels the hashing.</param>
    /// <returns>The list.</returns>
    public async Task<PieceList> HashNowAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var before = new FileInfo(path);
        before.Refresh();
        PieceList list;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, PieceList.PieceSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            list = await _hash(stream, cancellationToken).ConfigureAwait(false);
        }

        // A list saved under the new time would vouch for bytes the file no longer holds. The next ask hashes it again.
        var after = new FileInfo(path);
        if (!after.Exists || after.LastWriteTimeUtc != before.LastWriteTimeUtc || after.Length != before.Length || list.Size != after.Length)
        {
            _logger.LogDebug("{Path} changed while it was hashed, so its piece list is not kept", FormatUtilities.SanitizeForLog(path));
            return list;
        }

        _store.Set(path, before.LastWriteTimeUtc.Ticks, list);
        return list;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var path in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await HashNowAsync(path, stoppingToken).ConfigureAwait(false);
            }
            // One file that fails must not end the hashing of every other file.
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Could not hash {Path}", FormatUtilities.SanitizeForLog(path));
            }
            finally
            {
                _queued.TryRemove(path, out _);
            }
        }
    }
}
