using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// Proxies a connected server's images for the dashboard, since only this server can sign the request.
/// </summary>
public partial class ConfigurationController
{
    /// <summary>
    /// Streams an item's primary image from a source.
    /// </summary>
    /// <param name="itemId">The ID of the item on the source.</param>
    /// <param name="serverKey">The key of the server entry the image lives on, which defaults to the first source.</param>
    /// <param name="cancellationToken">Cancels the fetch from the source.</param>
    /// <returns>The image, or 404 when the server or image is unavailable.</returns>
    [HttpGet("ImageProxy")]
    [ProducesResponseType(Microsoft.AspNetCore.Http.StatusCodes.Status200OK)]
    [ProducesResponseType(Microsoft.AspNetCore.Http.StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetSourceImage(
        [FromQuery] Guid itemId,
        [FromQuery] string? serverKey = null,
        CancellationToken cancellationToken = default)
    {
        var server = _configManager.Configuration.ResolveServer(serverKey);
        if (server is null || !server.IsConfigured)
        {
            return NotFound();
        }

        if (await Utilities.ConfigurationUtilities.ValidateServerUrlForSsrfAsync(server.Url, server.AllowPrivateNetwork, cancellationToken).ConfigureAwait(false) != null)
        {
            return NotFound();
        }

        try
        {
            using var client = _clientFactory.Create(server);
            using var response = await client.OpenPrimaryImageAsync(itemId, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return NotFound();
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? string.Empty;

            // Anything but an image would run in this server's origin if opened.
            if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
            {
                return NotFound();
            }

            if (response.Content.Headers.ContentLength is > MaxImageBytes)
            {
                return NotFound();
            }

            var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            byte[]? bytes;
            await using (body.ConfigureAwait(false))
            {
                bytes = await StreamLimits.ReadCappedAsync(body, MaxImageBytes, cancellationToken).ConfigureAwait(false);
            }

            if (bytes == null)
            {
                return NotFound();
            }

            Response.Headers.CacheControl = "private, max-age=300";
            Response.Headers.XContentTypeOptions = "nosniff";
            return File(bytes, contentType);
        }
        catch (Exception ex) when (ex is InvalidOperationException or UriFormatException or ArgumentException or System.IO.IOException || ex.IsUnreachable(cancellationToken))
        {
            _logger.LogDebug(ex, "Image proxy fetch failed for {ItemId}", itemId);
            return NotFound();
        }
    }

    /// <summary>
    /// The most bytes a proxied image may hold. A larger body is not a real thumbnail.
    /// </summary>
    private const int MaxImageBytes = 8 * 1024 * 1024;
}
