using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Ends a connection on both servers. This server tells the other one first, then drops the connection and what it leaves behind.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class DisconnectService
{
    /// <summary>The route a server calls on a connection to say it ended the connection.</summary>
    public const string DisconnectPath = "/Zooid/Connect/Disconnect";

    /// <summary>How long this server waits for the other one to take a disconnect before it goes on alone.</summary>
    public static readonly TimeSpan TellLimit = TimeSpan.FromSeconds(10);

    private readonly ConnectionBook _book;
    private readonly ConnectionRows _rows;
    private readonly PeerCaller _peers;
    private readonly TimeProvider _time;
    private readonly ILogger<DisconnectService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="DisconnectService"/> class.
    /// </summary>
    /// <param name="book">Finds and removes connections.</param>
    /// <param name="rows">Removes what a cut connection leaves behind.</param>
    /// <param name="peers">Tells the other server.</param>
    /// <param name="time">The clock that ends a call the other server does not answer.</param>
    /// <param name="logger">Writes each disconnect and a call that did not reach the other server.</param>
    public DisconnectService(ConnectionBook book, ConnectionRows rows, PeerCaller peers, TimeProvider time, ILogger<DisconnectService> logger)
    {
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(peers);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _book = book;
        _rows = rows;
        _peers = peers;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Tells the other server, then disconnects it here. A server that cannot be reached or refuses never stops the disconnect.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <param name="cancellationToken">Cancels the call to the other server.</param>
    /// <returns><c>true</c> when there was a connection to disconnect.</returns>
    public async Task<bool> DisconnectAsync(string serverId, CancellationToken cancellationToken)
    {
        var entry = _book.Find(serverId);
        if (entry is null)
        {
            return false;
        }

        await TellAsync(entry, cancellationToken).ConfigureAwait(false);
        var gone = Forget(serverId);
        if (gone is not null)
        {
            _logger.LogInformation("Disconnected {Name} ({ServerId})", FormatUtilities.SanitizeForLog(gone.DisplayName), serverId);
        }

        return gone is not null;
    }

    /// <summary>
    /// Disconnects a server that ended the connection on its side. It never calls that server back.
    /// </summary>
    /// <param name="serverId">The ID of the server that ended it.</param>
    /// <returns><c>true</c> when it was a connection here.</returns>
    public bool Disconnected(string serverId)
    {
        var gone = Forget(serverId);
        if (gone is null)
        {
            return false;
        }

        _logger.LogInformation("{Name} ({ServerId}) ended the connection", FormatUtilities.SanitizeForLog(gone.DisplayName), serverId);
        return true;
    }

    private SourceServer? Forget(string serverId)
    {
        var gone = _book.Disconnect(serverId);
        if (gone is not null)
        {
            _rows.Forget(gone.Key, serverId);
        }

        return gone;
    }

    private async Task TellAsync(SourceServer entry, CancellationToken cancellationToken)
    {
        using var limit = new CancellationTokenSource(TellLimit, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, limit.Token);
        try
        {
            using var response = await _peers.SendAsync(entry, HttpMethod.Post, DisconnectPath, null, linked.Token, idempotent: true).ConfigureAwait(false);
            if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.NotFound)
            {
                _logger.LogDebug("Told {Name} ({ServerId}) of the disconnect, which answered {Status}", FormatUtilities.SanitizeForLog(entry.DisplayName), entry.PeerId, (int)response.StatusCode);
                return;
            }

            _logger.LogWarning("Disconnected {Name} ({ServerId}) here only, since it refused the disconnect with {Status}", FormatUtilities.SanitizeForLog(entry.DisplayName), entry.PeerId, (int)response.StatusCode);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Disconnected {Name} ({ServerId}) here only, since it could not be reached", FormatUtilities.SanitizeForLog(entry.DisplayName), entry.PeerId);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Disconnected {Name} ({ServerId}) here only, since it could not be called", FormatUtilities.SanitizeForLog(entry.DisplayName), entry.PeerId);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Disconnected {Name} ({ServerId}) here only, since it did not answer in time", FormatUtilities.SanitizeForLog(entry.DisplayName), entry.PeerId);
        }
    }
}
