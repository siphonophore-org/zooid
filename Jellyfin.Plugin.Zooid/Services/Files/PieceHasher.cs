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
    private readonly TimeProvider _time;
    private readonly ILogger<PieceHasher> _logger;
    private readonly Channel<string> _queue = Channel.CreateUnbounded<string>();
    private readonly ConcurrentDictionary<string, byte> _queued = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="PieceHasher"/> class.
    /// </summary>
    /// <param name="store">Keeps the piece lists.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public PieceHasher(PieceListStore store, TimeProvider time, ILogger<PieceHasher> logger)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _store = store;
        _time = time;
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
    /// Hashes a file now and keeps its list.
    /// </summary>
    /// <param name="path">The file's path.</param>
    /// <param name="cancellationToken">Cancels the hashing.</param>
    /// <returns>The list.</returns>
    public async Task<PieceList> HashNowAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var file = new FileInfo(path);
        PieceList list;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, PieceList.PieceSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
        await using (stream.ConfigureAwait(false))
        {
            list = await PieceList.HashAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        _store.Set(path, file.LastWriteTimeUtc.Ticks, list, _time.GetUtcNow().UtcDateTime);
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning("Could not hash {Path}: {Reason}", FormatUtilities.SanitizeForLog(path), ex.Message);
            }
            finally
            {
                _queued.TryRemove(path, out _);
            }
        }
    }
}
