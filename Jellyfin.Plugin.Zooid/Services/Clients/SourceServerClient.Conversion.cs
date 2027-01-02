using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>Asks the connected server for converted downloads.</summary>
public partial class SourceServerClient
{
    private Task<bool>? _converts;

    /// <summary>The route an item is asked for in another format through.</summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <returns>The path.</returns>
    public static string ConvertedPath(Guid itemId) => "/Zooid/Peer/Items/" + itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + "/Converted";

    /// <summary>Says whether the server converts downloads. The answer is kept for the life of this client.</summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns><c>true</c> when it does.</returns>
    public async Task<bool> ConvertsAsync(CancellationToken cancellationToken = default)
    {
        var asked = _converts;
        if (asked is null || asked.IsFaulted || asked.IsCanceled)
        {
            asked = _converts = AskAsync();
        }

        return await asked.ConfigureAwait(false);

        async Task<bool> AskAsync()
            => await GetPeerCapabilitiesAsync(cancellationToken).ConfigureAwait(false) is { } able && able.Features.Contains(ConversionFeature.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Asks for an item's file in a format, or how far it is.</summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <param name="wish">The format.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The answer.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed.</exception>
    public async Task<ConversionAnswer> AskConvertedAsync(Guid itemId, ConversionWish wish, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(wish);
        var (status, parsed, body) = await PeerRequestAsync<ConversionAnswer>(HttpMethod.Post, ConvertedPath(itemId), wish, cancellationToken).ConfigureAwait(false);
        return status is >= 200 and < 300 && parsed is not null
            ? parsed
            : throw new ReasonHttpException(TranslationKeys.PeerAnsweredTo, (System.Net.HttpStatusCode)status, status, "conversion", ReasonText.FromBody(body));
    }

    /// <summary>Tells the server this one is done with a converted file. A failure is ignored, since the server drops the file on its own later.</summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <param name="conversionId">The converted file's id.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that ends when the server was told.</returns>
    public async Task ReleaseConvertedAsync(Guid itemId, string conversionId, CancellationToken cancellationToken = default)
    {
        try
        {
            await PeerRequestAsync<ConversionAnswer>(HttpMethod.Delete, ConvertedPath(itemId) + "/" + Uri.EscapeDataString(conversionId), null, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "Could not release a converted file");
        }
    }

    /// <summary>Asks the server to stream one of its videos in a format.</summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <param name="wish">The format.</param>
    /// <param name="viewerId">The opaque ID the viewer has on that connection.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The stream, or null when the server does not answer with one.</returns>
    public async Task<ConvertedStreamAnswer?> OpenConvertedStreamAsync(Guid itemId, ConversionWish wish, string? viewerId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(wish);
        var (status, parsed, _) = await PeerRequestAsync<ConvertedStreamAnswer>(HttpMethod.Post, StreamPath(itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture)), new ConvertedStreamRequest { Wish = wish, ViewerId = viewerId }, cancellationToken).ConfigureAwait(false);
        return status is >= 200 and < 300 ? parsed : null;
    }

    /// <summary>Opens one segment of a converted stream, which the caller disposes.</summary>
    /// <param name="itemId">The item on the connected server.</param>
    /// <param name="streamId">The converted stream's ID.</param>
    /// <param name="track">The track.</param>
    /// <param name="segment">The segment, or -1 for the track's header.</param>
    /// <param name="viewerId">The opaque ID the viewer has on that connection.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The server's answer.</returns>
    public Task<HttpResponseMessage> OpenConvertedSegmentAsync(string itemId, string streamId, int track, int segment, string? viewerId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(itemId);
        ArgumentNullException.ThrowIfNull(streamId);
        var path = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{StreamPath(itemId)}/{Uri.EscapeDataString(streamId)}/{track}/{segment}?viewerId={Uri.EscapeDataString(viewerId ?? string.Empty)}");
        return SendPeerStreamAsync(path, null, false, cancellationToken);
    }

    private static string StreamPath(string itemId) => "/Zooid/Peer/Items/" + Uri.EscapeDataString(itemId) + "/ConvertedStream";
}
