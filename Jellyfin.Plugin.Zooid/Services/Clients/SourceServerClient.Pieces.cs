using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Files;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Reads an item's piece list from the connected server.
/// </summary>
public partial class SourceServerClient
{
    /// <summary>The route an item's piece list is read from.</summary>
    public static string PiecesPath(Guid itemId) => "/Zooid/Peer/Items/" + itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + "/Pieces";

    /// <summary>
    /// Reads an item's piece list, checked against the File ID the server names.
    /// </summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <param name="size">The file's size, which the list must fit.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The list and its permit, or null while the server is still making it.</returns>
    /// <exception cref="HttpRequestException">The server refused, or sent a list that does not make the File ID it named.</exception>
    public virtual Task<SourcePieces?> GetPieceListAsync(Guid itemId, long size, CancellationToken cancellationToken = default)
        => ReadPiecesAsync(PiecesPath(itemId), size, cancellationToken);

    /// <summary>Reads a converted file's piece list, checked against the File ID the server names.</summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <param name="conversionId">The converted file's id.</param>
    /// <param name="size">The converted file's size, which the list must fit.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The list.</returns>
    /// <exception cref="HttpRequestException">The server refused, or sent a list that does not make the File ID it named.</exception>
    public Task<SourcePieces?> GetConvertedPieceListAsync(Guid itemId, string conversionId, long size, CancellationToken cancellationToken = default)
        => ReadPiecesAsync(ConvertedPath(itemId) + "/" + Uri.EscapeDataString(conversionId) + "/Pieces", size, cancellationToken);

    /// <summary>Reads the piece list at a route.</summary>
    private async Task<SourcePieces?> ReadPiecesAsync(string path, long size, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var request = new HttpRequestMessage(HttpMethod.Get, _serverUrl + path);
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.Accepted)
        {
            return null;
        }

        var bytes = await ReadCappedAsync(response, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReasonHttpException(TranslationKeys.PeerAnsweredToNoBody, response.StatusCode, (int)response.StatusCode, "pieces");
        }

        var named = response.Headers.TryGetValues(Api.ZooidContentController.FileIdHeader, out var values) ? values.FirstOrDefault() : null;
        var list = PieceList.FromBytes(size, bytes, named)
            ?? throw new ReasonHttpException(TranslationKeys.PeerPiecesMisfit);
        var permit = response.Headers.TryGetValues(Connections.FilePermit.Header, out var permits) ? permits.FirstOrDefault() : null;
        return new SourcePieces(list, permit);
    }
}
