using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Services.Links;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Fills one file into the pool cache from its source: the source's piece list first, then the file into a part file,
/// resumed when the read drops, checked against the piece list, and only then taken into the pool.
/// A fill waits while any link streams from this server, and keeps to Pool fill speed and the download speed. At Monthly data
/// it stops and keeps its part file, which a fill in a later month picks up where it stopped.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class PoolFiller
{
    /// <summary>How long to wait between looks at whether a link still streams from this server.</summary>
    public static readonly TimeSpan PauseCheck = TimeSpan.FromSeconds(15);

    /// <summary>How long a source may send nothing before its read counts as dropped.</summary>
    public static readonly TimeSpan StallTimeout = StreamUtilities.DefaultIdleTimeout;

    /// <summary>How many times one fill is picked up again after its read drops.</summary>
    public const int MaxResumes = 3;

    private const int BufferBytes = 81920;

    private readonly IPluginConfigurationManager _config;
    private readonly ISourceServerClientFactory _clients;
    private readonly LinkCache _cache;
    private readonly PoolAllowance _allowance;
    private readonly LinkSessions _sessions;
    private readonly TimeProvider _time;
    private readonly ILogger<PoolFiller> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SpeedBucket _speed = new(1, 1);

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolFiller"/> class.
    /// </summary>
    /// <param name="config">Reads the speed settings.</param>
    /// <param name="clients">Builds a client for each source.</param>
    /// <param name="cache">Holds room for each fill under the shared Cache size.</param>
    /// <param name="allowance">Counts what fills move against Monthly data.</param>
    /// <param name="sessions">Says whether a link streams from this server, which pauses fills.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public PoolFiller(IPluginConfigurationManager config, ISourceServerClientFactory clients, LinkCache cache, PoolAllowance allowance, LinkSessions sessions, TimeProvider time, ILogger<PoolFiller> logger)
        : this(config, clients, cache, allowance, sessions, time, logger, (wait, token) => Task.Delay(wait, time, token))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PoolFiller"/> class with its own way to wait, so a test controls time.
    /// </summary>
    /// <param name="config">Reads the speed settings.</param>
    /// <param name="clients">Builds a client for each source.</param>
    /// <param name="cache">Holds room for each fill under the shared Cache size.</param>
    /// <param name="allowance">Counts what fills move against Monthly data.</param>
    /// <param name="sessions">Says whether a link streams from this server, which pauses fills.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="delay">Waits, for a pause and for the speed limit.</param>
    public PoolFiller(IPluginConfigurationManager config, ISourceServerClientFactory clients, LinkCache cache, PoolAllowance allowance, LinkSessions sessions, TimeProvider time, ILogger<PoolFiller> logger, Func<TimeSpan, CancellationToken, Task> delay)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(allowance);
        ArgumentNullException.ThrowIfNull(sessions);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(delay);
        _config = config;
        _clients = clients;
        _cache = cache;
        _allowance = allowance;
        _sessions = sessions;
        _time = time;
        _logger = logger;
        _delay = delay;
    }

    /// <summary>Whether the pool cache already holds a row's file as its source has it now.</summary>
    /// <param name="pool">The pool cache.</param>
    /// <param name="server">The row's source.</param>
    /// <param name="row">The link row.</param>
    /// <returns><c>true</c> when the file is held.</returns>
    public static bool Holds(PoolStore pool, SourceServer server, SyncItem row)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(row);
        return pool.List().Any(e => e.FromServerId == server.PeerId && string.Equals(e.SourceItemId, row.SourceItemId, StringComparison.OrdinalIgnoreCase) && e.Size == row.SourceSize);
    }

    /// <summary>
    /// Fills one file of a title into the pool cache, unless the pool already holds it.
    /// </summary>
    /// <param name="pool">The pool cache, online.</param>
    /// <param name="server">The source's server entry.</param>
    /// <param name="row">The link row that names the file on the source.</param>
    /// <param name="title">The title the file belongs to, with its score and reason.</param>
    /// <param name="cancellationToken">Cancels the fill.</param>
    /// <returns>How the fill ended.</returns>
    public async Task<PoolFill> FillAsync(PoolStore pool, SourceServer server, SyncItem row, (string TitleId, double Score, PoolReason Reason) title, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(row);
        if (Holds(pool, server, row))
        {
            return PoolFill.Held;
        }

        if (_allowance.Reached())
        {
            return PoolFill.DataReached;
        }

        if (!Guid.TryParse(row.SourceItemId, out var itemId))
        {
            return PoolFill.Failed;
        }

        using var client = _clients.Create(server);
        PieceList? pieces;
        try
        {
            pieces = (await client.GetPieceListAsync(itemId, row.SourceSize, cancellationToken).ConfigureAwait(false))?.List;
        }
        catch (Exception ex) when (ex.IsUnreachable(cancellationToken))
        {
            _logger.LogDebug(ex, "Could not read the piece list of {Path} from '{Server}', so it is not filled this run", FormatUtilities.SanitizeForLog(row.SourcePath), FormatUtilities.SanitizeForLog(server.DisplayName));
            return PoolFill.Failed;
        }

        // A file is held only once its source can vouch for every piece, so a play can check what a holder sends.
        if (pieces is null)
        {
            return PoolFill.Waiting;
        }

        // A part kept for another copy of this item is of a file that changed on the source, so no fill picks it up.
        foreach (var stale in pool.KeptParts().Where(k => k.FromServerId == server.PeerId && string.Equals(k.SourceItemId, row.SourceItemId, StringComparison.OrdinalIgnoreCase) && k.FileId != pieces.FileId))
        {
            pool.DropPart(stale.FileId);
        }

        var kept = pool.KeptParts().FirstOrDefault(k => k.FileId == pieces.FileId);
        var part = pool.PartPathFor(pieces.FileId);
        var alreadyHere = kept is not null && File.Exists(part) ? new FileInfo(part).Length : 0;
        using var room = _cache.ReservePoolRoom(row.SourceSize, new HashSet<string>(StringComparer.Ordinal) { title.TitleId }, alreadyHere);
        if (room is null)
        {
            return PoolFill.NoRoom;
        }

        try
        {
            var (ended, validator) = await DownloadAsync(client, itemId, part, row.SourceSize, kept?.Validator, cancellationToken).ConfigureAwait(false);
            if (ended == PoolFill.DataReached && !string.IsNullOrEmpty(validator) && File.Exists(part))
            {
                pool.KeepPart(new PoolPart { FileId = pieces.FileId, TitleId = title.TitleId, FromServerId = server.PeerId, SourceItemId = row.SourceItemId, Validator = validator });
                return ended;
            }

            if (ended != PoolFill.Filled)
            {
                Discard(pool, pieces.FileId, part);
                return ended;
            }

            var stream = new FileStream(part, FileMode.Open, FileAccess.Read, FileShare.Read, PieceList.PieceSize, FileOptions.SequentialScan | FileOptions.Asynchronous);
            PieceList local;
            await using (stream.ConfigureAwait(false))
            {
                local = await PieceList.HashAsync(stream, cancellationToken).ConfigureAwait(false);
            }

            if (!string.Equals(local.FileId, pieces.FileId, StringComparison.Ordinal))
            {
                _logger.LogWarning("The copy of {Path} from '{Server}' does not match its piece list, so it was not taken into the pool cache", FormatUtilities.SanitizeForLog(row.SourcePath), FormatUtilities.SanitizeForLog(server.DisplayName));
                Discard(pool, pieces.FileId, part);
                return PoolFill.Failed;
            }

            var taken = pool.Complete(new PoolEntry
            {
                FileId = pieces.FileId,
                TitleId = title.TitleId,
                FromServerId = server.PeerId,
                SourceItemId = row.SourceItemId,
                Size = row.SourceSize,
                Extension = Extension(row.SourcePath),
                FilledUtc = _time.GetUtcNow().UtcDateTime,
                Score = title.Score,
                Reason = title.Reason
            });
            if (!taken)
            {
                Discard(pool, pieces.FileId, part);
            }

            return taken ? PoolFill.Filled : PoolFill.Failed;
        }
        catch (OperationCanceledException)
        {
            Discard(pool, pieces.FileId, part);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Could not write {Path} into the pool cache", FormatUtilities.SanitizeForLog(row.SourcePath));
            Discard(pool, pieces.FileId, part);
            return PoolFill.Failed;
        }
        finally
        {
            _allowance.Flush();
        }
    }

    /// <summary>
    /// Downloads a file into its part file, resuming from what arrived when the read drops or a pause closed it.
    /// With the validator of a kept part file, it picks up from that part file's end. It also gives the latest validator.
    /// </summary>
    private async Task<(PoolFill Ended, string? Validator)> DownloadAsync(SourceServerClient client, Guid itemId, string part, long size, string? validator, CancellationToken cancellationToken)
    {
        var resumes = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        try
        {
            while (true)
            {
                await WaitWhileStreamingAsync(cancellationToken).ConfigureAwait(false);
                var kept = validator is not null && File.Exists(part) ? new FileInfo(part).Length : 0;
                try
                {
                    var download = await client.DownloadFileFromAsync(itemId, kept, validator, cancellationToken).ConfigureAwait(false);
                    validator = download.Validator;
                    var ended = await CopyAsync(download, part, size, buffer, cancellationToken).ConfigureAwait(false);
                    if (ended is not null)
                    {
                        return (ended.Value, validator);
                    }
                }
                catch (Exception ex) when ((ex is IOException or InvalidOperationException || ex.IsUnreachable(cancellationToken)) && !cancellationToken.IsCancellationRequested)
                {
                    if (++resumes > MaxResumes)
                    {
                        _logger.LogDebug(ex, "Gave up a pool fill of item {Item} after {Resumes} tries", itemId, resumes);
                        return (PoolFill.Failed, validator);
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Copies one answer into the part file. Returns how the fill ended, or null when a link started streaming and the fill paused.
    /// </summary>
    private async Task<PoolFill?> CopyAsync(SourceDownload download, string part, long size, byte[] buffer, CancellationToken cancellationToken)
    {
        await using var body = download.Stream.ConfigureAwait(false);
        using var stall = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var file = new FileStream(part, download.Offset > 0 ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 0, FileOptions.Asynchronous);
        await using (file.ConfigureAwait(false))
        {
            var written = download.Offset;
            while (true)
            {
                int read;
                stall.CancelAfter(StallTimeout);
                try
                {
                    read = await download.Stream.ReadAsync(buffer.AsMemory(0, BufferBytes), stall.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new ReasonIOException(TranslationKeys.PoolSourceStalled, ex, StallTimeout.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture));
                }

                stall.CancelAfter(Timeout.InfiniteTimeSpan);
                if (read == 0)
                {
                    return written == size ? PoolFill.Filled : throw new ReasonIOException(TranslationKeys.PoolSourceShort, null, written, size);
                }

                written += read;
                if (written > size)
                {
                    return PoolFill.Failed;
                }

                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);

                // The last bytes of a file finish it, even when they pass Monthly data.
                if (!_allowance.Take(read) && written < size)
                {
                    return PoolFill.DataReached;
                }

                // A fill keeps under its own speed and shares the download speed with Content downloads.
                var wait = TimeSpan.Zero;
                var rate = _config.Configuration.GetPoolFillSpeedBytes(_time.GetLocalNow().Hour);
                if (rate > 0)
                {
                    _speed.SetRate(rate);
                    wait = _speed.Take(read);
                }

                var shared = _config.Configuration.GetEffectiveDownloadSpeedBytes();
                if (shared > 0)
                {
                    DownloadService.SharedSpeed.SetRate(shared);
                    var sharedWait = DownloadService.SharedSpeed.Take(read);
                    wait = sharedWait > wait ? sharedWait : wait;
                }

                if (wait > TimeSpan.Zero)
                {
                    await _delay(wait, cancellationToken).ConfigureAwait(false);
                }

                // A play never waits on a fill, so a stream that starts closes the read until it ends.
                if (_sessions.Count() > 0)
                {
                    return null;
                }
            }
        }
    }

    /// <summary>Waits until no link streams from this server.</summary>
    private async Task WaitWhileStreamingAsync(CancellationToken cancellationToken)
    {
        while (_sessions.Count() > 0)
        {
            await _delay(PauseCheck, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The file's extension, kept short and plain, as the pool names its files.</summary>
    private static string Extension(string path)
    {
        var clean = new string(Path.GetExtension(path).Where(char.IsLetterOrDigit).Take(8).ToArray());
        return clean.Length == 0 ? string.Empty : "." + clean.ToLowerInvariant();
    }

    /// <summary>Deletes a fill's part file and forgets it was kept.</summary>
    private void Discard(PoolStore pool, string fileId, string path)
    {
        Delete(path);
        pool.DropPart(fileId);
    }

    private void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "Could not delete the pool part file {Path}, so the next tidy clears it", path);
        }
    }
}
