using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Sdk.Generated.Models;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Reads item images from the connected server's signed metadata routes.
/// </summary>
public partial class SourceServerClient
{
    /// <summary>
    /// Gets the route that lists an item's images.
    /// </summary>
    /// <param name="itemId">The source id of the item.</param>
    /// <returns>The path under the Server URL.</returns>
    public static string ImagesPath(Guid itemId) => "/Zooid/Metadata/Images/" + itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Gets the route that serves one of an item's images.
    /// </summary>
    /// <param name="itemId">The source id of the item.</param>
    /// <param name="imageType">The image type, such as Primary.</param>
    /// <param name="imageIndex">The image's index, or null for the first.</param>
    /// <returns>The path under the Server URL.</returns>
    public static string ImagePath(Guid itemId, string imageType, int? imageIndex)
    {
        ArgumentNullException.ThrowIfNull(imageType);
        return ImagesPath(itemId) + "/" + Uri.EscapeDataString(imageType)
            + (imageIndex.HasValue ? "/" + imageIndex.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty);
    }

    /// <summary>
    /// Lists a source item's images with their sizes and dimensions.
    /// </summary>
    /// <param name="itemId">The source item whose images are listed.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The images, or null when the request failed, in which case image changes may go unseen.</returns>
    public async Task<List<ImageInfo>?> GetItemImageInfoAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            using var request = new HttpRequestMessage(HttpMethod.Get, _serverUrl + ImagesPath(itemId));
            var bytes = await SendForBytesAsync(request, cancellationToken).ConfigureAwait(false);
            return JellyfinJson.List(bytes, ImageInfo.CreateFromDiscriminatorValue);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to get image info for item {ItemId}. Image sizes will be unavailable and image changes may go undetected", itemId);
            return null;
        }
    }

    /// <summary>
    /// Reads an image's size from a HEAD request, since the source's <see cref="ImageInfo.Size"/> goes stale when the file is replaced on disk.
    /// </summary>
    /// <param name="itemId">The source item the image belongs to.</param>
    /// <param name="imageType">The image type, such as Primary.</param>
    /// <param name="imageIndex">The image's index, or null for the first.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The size in bytes, or null when it cannot be read.</returns>
    public async Task<long?> GetItemImageContentLengthAsync(
        Guid itemId,
        string imageType,
        int? imageIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageType);

        using var request = new HttpRequestMessage(HttpMethod.Head, _serverUrl + ImagePath(itemId, imageType, imageIndex));
        try
        {
            using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return response.Content.Headers.ContentLength;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "HEAD for image size failed: {ImageType}/{Index} on {ItemId}", FormatUtilities.SanitizeForLog(imageType), imageIndex, itemId);
            return null;
        }
    }

    /// <summary>
    /// Opens a source item's image as a stream that also disposes the request and response.
    /// </summary>
    /// <param name="itemId">The source item the image belongs to.</param>
    /// <param name="imageType">The image type, such as Primary or Backdrop.</param>
    /// <param name="imageIndex">The image's index for a type that holds several, or null for the first.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The stream and its content type, or two nulls on failure.</returns>
    public async Task<(Stream? Stream, string? ContentType)> DownloadItemImageAsync(
        Guid itemId,
        string imageType,
        int? imageIndex,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(imageType);

        HttpResponseMessage? response = null;
        HttpRequestMessage? request = null;
        var ownershipTransferred = false;
        try
        {
            request = new HttpRequestMessage(HttpMethod.Get, _serverUrl + ImagePath(itemId, imageType, imageIndex));
            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("Failed to download image {ImageType}/{Index} for item {ItemId}: {StatusCode}",
                    FormatUtilities.SanitizeForLog(imageType), imageIndex, itemId, response.StatusCode);
                return (null, null);
            }

            var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/jpeg";
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);

            var wrapper = new ResponseDisposingStream(stream, response, request);
            ownershipTransferred = true;
            return (wrapper, contentType);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to download image {ImageType}/{Index} for item {ItemId}", FormatUtilities.SanitizeForLog(imageType), imageIndex, itemId);
            return (null, null);
        }
        finally
        {
            // The returned stream owns the request and response once it is handed out.
            if (!ownershipTransferred)
            {
                DisposeQuiet(response);
                DisposeQuiet(request);
            }
        }
    }

    /// <summary>
    /// Opens the primary image of an item on the source. The caller disposes the response.
    /// </summary>
    /// <param name="id">The source's id of the item.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The source's response, with only its headers read.</returns>
    public async Task<HttpResponseMessage> OpenPrimaryImageAsync(Guid id, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _serverUrl + ImagePath(id, "Primary", null));
        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }
}
