using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Calls a connected server's depot routes: what its pool cache holds, a pool file, and how often its items were played.
/// </summary>
public partial class SourceServerClient
{
    /// <summary>The route a holder answers its pool cache on.</summary>
    public const string HoldingsPath = "/Zooid/Depot/Holdings";

    /// <summary>The route a holder serves a pool file on, by File ID.</summary>
    public const string PoolFilePath = "/Zooid/Depot/File/";

    /// <summary>The route a source answers recent plays on.</summary>
    public const string PlaysPath = "/Zooid/Content/Plays";

    /// <summary>
    /// Reads what the connected server's pool cache holds from this server and from the sources that vouched for this server.
    /// </summary>
    /// <param name="vouches">One vouch from each source whose titles the holder may name. Only the first <see cref="Api.ZooidDepotController.MaxSources"/> are sent, and titles from other sources are left out.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The holdings, or null when the server keeps no pool cache.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed.</exception>
    public virtual async Task<PoolHoldings?> GetHoldingsAsync(IEnumerable<HoldingsVouch>? vouches = null, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var request = new HoldingsRequest
        {
            Vouches = (vouches ?? Enumerable.Empty<HoldingsVouch>())
                .Where(v => !string.IsNullOrEmpty(v.ServerId) && !string.IsNullOrEmpty(v.Vouch))
                .DistinctBy(v => v.ServerId, StringComparer.Ordinal)
                .Take(Api.ZooidDepotController.MaxSources)
                .ToList()
        };
        var (status, parsed, body) = await PeerRequestAsync<PoolHoldings>(HttpMethod.Post, HoldingsPath, request, cancellationToken).ConfigureAwait(false);

        // Only a missing route or pool says the server holds nothing.
        if (status == 404)
        {
            return null;
        }

        if (status is < 200 or >= 300)
        {
            throw new ReasonHttpException(TranslationKeys.PeerAnsweredTo, (System.Net.HttpStatusCode)status, status, "holdings", ReasonText.FromBody(body));
        }

        return parsed;
    }

    /// <summary>
    /// Asks the connected server how often each of its items was played in the last 30 days, in batches.
    /// </summary>
    /// <param name="itemIds">The items, by their ID there.</param>
    /// <param name="cancellationToken">Cancels the requests.</param>
    /// <returns>The plays by item ID. An item the server does not offer this one is left out.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed.</exception>
    public virtual async Task<Dictionary<string, int>> GetPlaysAsync(IReadOnlyCollection<string> itemIds, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemIds);
        ObjectDisposedException.ThrowIf(_disposed, this);
        var plays = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var batch in itemIds.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(PlaysRequest.MaxItems))
        {
            var (status, parsed, body) = await PeerRequestAsync<PlaysAnswer>(HttpMethod.Post, PlaysPath, new PlaysRequest { ItemIds = batch.ToList() }, cancellationToken).ConfigureAwait(false);
            if (status is < 200 or >= 300 || parsed is null)
            {
                throw new ReasonHttpException(TranslationKeys.PeerAnsweredTo, (System.Net.HttpStatusCode)status, status, "plays", ReasonText.FromBody(body));
            }

            foreach (var (id, count) in parsed.Plays)
            {
                plays[id] = Math.Max(0, count);
            }
        }

        return plays;
    }

    /// <summary>
    /// Opens a pool file on the connected server, for a viewer here.
    /// </summary>
    /// <param name="fileId">The file's File ID.</param>
    /// <param name="permit">The file's source's permit for this server.</param>
    /// <param name="viewerId">The opaque ID this server gives the viewer there, which its stream limits count.</param>
    /// <param name="range">The Range header to send, or null for the whole file.</param>
    /// <param name="head">Whether to ask for the headers only.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The response, which the caller disposes.</returns>
    public virtual async Task<HttpResponseMessage> OpenPoolFileAsync(string fileId, string permit, string? viewerId, string? range, bool head, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileId);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrEmpty(permit);
        var path = PoolFilePath + Uri.EscapeDataString(fileId) + "?permit=" + Uri.EscapeDataString(permit)
            + (string.IsNullOrEmpty(viewerId) ? string.Empty : "&viewerId=" + Uri.EscapeDataString(viewerId));
        return await SendPeerStreamAsync(path, range, head, cancellationToken).ConfigureAwait(false);
    }
}
