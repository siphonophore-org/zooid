using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Catalog;
using Jellyfin.Sdk.Generated.Models;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Reads the connected server's catalog through its signed catalog routes, which answer in Jellyfin's own JSON shape.
/// </summary>
public partial class SourceServerClient
{
    /// <summary>The route that reads a page of items.</summary>
    public const string CatalogItemsPath = "/Zooid/Catalog/Items";

    /// <summary>The route that lists the offered libraries.</summary>
    public const string CatalogLibrariesPath = "/Zooid/Catalog/Libraries";

    /// <summary>
    /// Builds a catalog question from the SDK's names for kinds, fields, and sort orders.
    /// </summary>
    /// <param name="types">The kinds of item to return, or null for all.</param>
    /// <param name="fields">The extra fields to fill, or null for none.</param>
    /// <param name="sortBy">The sort fields, or null for the server's order.</param>
    /// <returns>The question, asking for image tags, with the rest left at its defaults.</returns>
    public static CatalogQuery Query(IEnumerable<BaseItemKind>? types = null, IEnumerable<ItemFields>? fields = null, IEnumerable<ItemSortBy>? sortBy = null) => new()
    {
        IncludeItemTypes = types?.Select(t => t.ToString()).ToList() ?? new List<string>(),
        Fields = fields?.Select(f => f.ToString()).ToList() ?? new List<string>(),
        SortBy = sortBy?.Select(s => s.ToString()).ToList() ?? new List<string>(),
        // Metadata, people, and links read an item's images from its image tags.
        EnableImages = true,
    };

    /// <summary>
    /// Asks the connected server's catalog one question and parses its page. A page larger than the server
    /// serves at once is read in several requests, so a caller's short page still means the end.
    /// </summary>
    /// <param name="query">The question.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The page the server answered with.</returns>
    /// <exception cref="HttpRequestException">Thrown with the status when the server refuses or fails.</exception>
    public async Task<BaseItemDtoQueryResult> CatalogItemsAsync(CatalogQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Limit <= CatalogQuery.MaxLimit)
        {
            return await CatalogPageAsync(query, cancellationToken).ConfigureAwait(false);
        }

        var wanted = query.Limit;
        var items = new List<BaseItemDto>();
        BaseItemDtoQueryResult? last = null;
        while (items.Count < wanted)
        {
            var part = await CatalogPageAsync(CopyOf(query, query.StartIndex + items.Count, Math.Min(CatalogQuery.MaxLimit, wanted - items.Count)), cancellationToken).ConfigureAwait(false);
            last = part;
            items.AddRange(part.Items ?? new List<BaseItemDto>());
            if (part.Items is null || part.Items.Count < CatalogQuery.MaxLimit)
            {
                break;
            }
        }

        return new BaseItemDtoQueryResult { Items = items, TotalRecordCount = last?.TotalRecordCount, StartIndex = query.StartIndex };
    }

    private static CatalogQuery CopyOf(CatalogQuery query, int startIndex, int limit) => new()
    {
        ParentId = query.ParentId,
        Ids = query.Ids,
        Paths = query.Paths,
        IncludeItemTypes = query.IncludeItemTypes,
        Recursive = query.Recursive,
        Fields = query.Fields,
        StartIndex = startIndex,
        Limit = limit,
        SortBy = query.SortBy,
        Descending = query.Descending,
        SearchTerm = query.SearchTerm,
        MinDateLastSaved = query.MinDateLastSaved,
        PersonName = query.PersonName,
        EnableImages = query.EnableImages,
    };

    private async Task<BaseItemDtoQueryResult> CatalogPageAsync(CatalogQuery query, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var request = new HttpRequestMessage(HttpMethod.Post, _serverUrl + CatalogItemsPath)
        {
            Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(query, PeerJsonOptions), System.Text.Encoding.UTF8, "application/json")
        };
        var bytes = await SendForBytesAsync(request, cancellationToken).ConfigureAwait(false);
        return JellyfinJson.Object(bytes, BaseItemDtoQueryResult.CreateFromDiscriminatorValue)
            ?? throw new ReasonHttpException(TranslationKeys.PeerCatalogEmpty);
    }

    /// <summary>
    /// Lists the libraries the connected server offers this one, throwing when it cannot be asked.
    /// </summary>
    private async Task<List<VirtualFolderInfo>> CatalogLibrariesAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var request = new HttpRequestMessage(HttpMethod.Get, _serverUrl + CatalogLibrariesPath);
        var bytes = await SendForBytesAsync(request, cancellationToken).ConfigureAwait(false);
        return JellyfinJson.List(bytes, VirtualFolderInfo.CreateFromDiscriminatorValue);
    }

    /// <summary>
    /// Sends a request and reads its whole answer, throwing with the status when it is not a success.
    /// </summary>
    private async Task<byte[]> SendForBytesAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var content = await ReadCappedAsync(response, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ReasonHttpException(TranslationKeys.PeerAnsweredPath, response.StatusCode, (int)response.StatusCode, request.RequestUri?.AbsolutePath, ReasonText.FromBody(RefusalText(content)));
        }

        return content;
    }

    /// <summary>
    /// Says whether a failure is one the server answered with a status, which a caller must not read as no items.
    /// </summary>
    /// <param name="ex">The failure.</param>
    /// <returns><c>true</c> when the server answered with an error status.</returns>
    private static bool Answered(Exception ex) => ex is HttpRequestException { StatusCode: not null };
}
