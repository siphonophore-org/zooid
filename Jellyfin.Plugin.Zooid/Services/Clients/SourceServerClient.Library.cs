using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Catalog;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Sdk.Generated.Models;
using Siphonophore.Stolon;
using Microsoft.Extensions.Logging;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Library listings, item lookups, file and companion downloads, and the shared paging loop.
/// </summary>
public partial class SourceServerClient
{
    /// <summary>The kinds of item that are files Content sync copies, books and audiobooks included.</summary>
    public static readonly BaseItemKind[] MediaKinds = { BaseItemKind.Movie, BaseItemKind.Episode, BaseItemKind.Audio, BaseItemKind.Video, BaseItemKind.AudioBook, BaseItemKind.Book };

    /// <summary>The fields a listing of media files reads.</summary>
    private static readonly ItemFields[] LeafFields = { ItemFields.Path, ItemFields.DateCreated, ItemFields.MediaSources };

    /// <summary>The fields the Library filter picker shows.</summary>
    private static readonly ItemFields[] PickerFields = { ItemFields.Path, ItemFields.Overview, ItemFields.DateCreated, ItemFields.ChildCount };

    /// <summary>
    /// Gets the route that serves an item's file.
    /// </summary>
    /// <param name="itemId">The source id of the item.</param>
    /// <returns>The path under the Server URL.</returns>
    public static string FilePath(Guid itemId) => "/Zooid/Peer/Items/" + itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + "/File";

    /// <summary>
    /// Gets the route that serves an item's external subtitle file.
    /// </summary>
    /// <param name="itemId">The source id of the item.</param>
    /// <param name="streamIndex">The subtitle's media stream index.</param>
    /// <returns>The path under the Server URL.</returns>
    public static string CompanionPath(Guid itemId, int streamIndex) =>
        "/Zooid/Peer/Items/" + itemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture) + "/Companions/" + streamIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Lists the media files one whitelisted item stands for, the item itself or every file under it. It walks
    /// one folder at a time, since a recursive query by parent returns nothing for a series.
    /// </summary>
    /// <param name="whitelistedId">The source id of the whitelisted item.</param>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <returns>The leaf items the whitelisted item stands for.</returns>
    public async Task<List<BaseItemDto>> GetWhitelistedItemLeavesAsync(
        Guid whitelistedId,
        CancellationToken cancellationToken = default)
    {
        var leafTypes = new HashSet<BaseItemDto_Type?>
        {
            BaseItemDto_Type.Movie,
            BaseItemDto_Type.Episode,
            BaseItemDto_Type.Audio,
            BaseItemDto_Type.Video,
            BaseItemDto_Type.AudioBook,
            BaseItemDto_Type.Book
        };

        var result = new List<BaseItemDto>();
        var seen = new HashSet<Guid>();

        BaseItemDto? rootItem;

        // Every failure rethrows, since an empty answer would read as files removed.
        var rootQuery = Query(fields: LeafFields);
        rootQuery.Ids.Add(whitelistedId);
        var rootPage = await CatalogItemsAsync(rootQuery, cancellationToken).ConfigureAwait(false);
        rootItem = rootPage?.Items?.FirstOrDefault();

        // An entry gone from the source fails, so its files are not read as removed.
        if (rootItem == null || !rootItem.Id.HasValue)
        {
            throw new ReasonException(TranslationKeys.SourceAllowListGone, whitelistedId);
        }

        if (leafTypes.Contains(rootItem.Type))
        {
            result.Add(rootItem);
            await ApplyPeerLinksAsync(result, cancellationToken).ConfigureAwait(false);
            return result;
        }

        var queue = new Queue<Guid>();

        // A playlist does not answer child queries, so its members seed the walk.
        if (rootItem.Type == BaseItemDto_Type.Playlist)
        {
            var members = await GetPlaylistItemsAsync(rootItem.Id.Value, cancellationToken).ConfigureAwait(false);
            foreach (var member in members)
            {
                if (!member.Id.HasValue)
                {
                    continue;
                }

                if (leafTypes.Contains(member.Type))
                {
                    if (seen.Add(member.Id.Value))
                    {
                        result.Add(member);
                    }
                }
                else if (seen.Add(member.Id.Value))
                {
                    queue.Enqueue(member.Id.Value);
                }
            }
        }
        else
        {
            queue.Enqueue(rootItem.Id.Value);
        }

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var parentId = queue.Dequeue();

            var parentSeen = new HashSet<Guid>();
            await PageThroughAsync(
                async (startIndex, pageSize, ct) =>
                {
                    // Every failure rethrows, since a list cut short would read as files removed.
                    var query = Query(fields: LeafFields, sortBy: new[] { ItemSortBy.SortName });
                    query.ParentId = parentId;
                    query.StartIndex = startIndex;
                    query.Limit = pageSize;
                    return await CatalogItemsAsync(query, ct).ConfigureAwait(false);
                },
                CatalogQuery.MaxLimit,
                child =>
                {
                    if (!child.Id.HasValue)
                    {
                        return;
                    }

                    // A repeat within one folder means the pages shifted and an item was skipped.
                    if (!parentSeen.Add(child.Id.Value))
                    {
                        throw new ReasonException(TranslationKeys.SourceListRepeated, parentId);
                    }

                    // A collection's children may rightly repeat across whitelist entries.
                    if (!seen.Add(child.Id.Value))
                    {
                        return;
                    }

                    if (leafTypes.Contains(child.Type))
                    {
                        result.Add(child);
                    }
                    else
                    {
                        queue.Enqueue(child.Id.Value);
                    }
                },
                PageEnd.NullOrEmptyEnds,
                (expected, fetched) => ReasonText.Of(TranslationKeys.SourceListChanged, parentId, expected, fetched),
                cancellationToken).ConfigureAwait(false);
        }

        await ApplyPeerLinksAsync(result, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// Reads one page of a library's media files. The order is stable on ties, and callers compare the
    /// reported total with what they fetched to catch a library that changed during the scan.
    /// </summary>
    /// <param name="libraryId">The source library to list.</param>
    /// <param name="startIndex">The index of the page's first item.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="changedSince">Only items saved since this time, or null for all.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The page, or null when it could not be read for a reason other than an HTTP error.</returns>
    public async Task<BaseItemDtoQueryResult?> GetLibraryItemsAsync(
        Guid libraryId,
        int startIndex = 0,
        int limit = 100,
        DateTime? changedSince = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var query = Query(MediaKinds, LeafFields, new[] { ItemSortBy.DateCreated, ItemSortBy.SortName, ItemSortBy.IndexNumber });
            query.ParentId = libraryId;
            query.Recursive = true;
            query.MinDateLastSaved = changedSince.HasValue ? UtcTime.AsUtc(changedSince.Value) : null;
            query.StartIndex = startIndex;
            query.Limit = limit;
            return await WithPeerLinksAsync(await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !Answered(ex))
        {
            _logger.LogError(ex, "Failed to get items from library {LibraryId}", libraryId);
            return null;
        }
    }

    /// <summary>
    /// Lists the source server's collections for the Library filter picker. Collections live outside libraries,
    /// so the whole server is searched.
    /// </summary>
    /// <param name="searchTerm">Text the collection names must match, or null for all.</param>
    /// <param name="startIndex">The index of the page's first collection.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The page of collections, or null when it could not be read.</returns>
    public async Task<BaseItemDtoQueryResult?> GetCollectionsAsync(
        string? searchTerm = null,
        int startIndex = 0,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var query = Query(new[] { BaseItemKind.BoxSet }, PickerFields, new[] { ItemSortBy.SortName });
            query.Recursive = true;
            query.StartIndex = startIndex;
            query.Limit = limit;
            query.SearchTerm = string.IsNullOrWhiteSpace(searchTerm) ? null : searchTerm;
            return await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to list collections from source server");
            return null;
        }
    }

    /// <summary>
    /// Reads a playlist's members, throwing on any error or change during the walk, since a list cut short
    /// would read as items removed from the source.
    /// </summary>
    private async Task<List<BaseItemDto>> GetPlaylistItemsAsync(Guid playlistId, CancellationToken cancellationToken)
    {
        var members = new List<BaseItemDto>();
        var memberIds = new HashSet<Guid>();
        await PageThroughAsync(
            async (startIndex, pageSize, ct) =>
            {
                var query = Query(fields: LeafFields);
                query.ParentId = playlistId;
                query.StartIndex = startIndex;
                query.Limit = pageSize;
                return await CatalogItemsAsync(query, ct).ConfigureAwait(false);
            },
            CatalogQuery.MaxLimit,
            item =>
            {
                // A playlist may hold an item twice, which is not a shifted page.
                if (item.Id.HasValue && memberIds.Add(item.Id.Value))
                {
                    members.Add(item);
                }
            },
            PageEnd.NullOrEmptyEnds,
            (expected, fetched) => ReasonText.Of(TranslationKeys.SourceListChanged, playlistId, expected, fetched),
            cancellationToken,
            stopAtTotal: false).ConfigureAwait(false);

        await ApplyPeerLinksAsync(members, cancellationToken).ConfigureAwait(false);
        return members;
    }

    /// <summary>
    /// Lists the source server's playlists for the Library filter picker. Playlists live outside libraries,
    /// so the whole server is searched.
    /// </summary>
    /// <param name="searchTerm">Text the playlist names must match, or null for all.</param>
    /// <param name="startIndex">The index of the page's first playlist.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The page of playlists, or null when it could not be read.</returns>
    public async Task<BaseItemDtoQueryResult?> GetPlaylistsAsync(
        string? searchTerm = null,
        int startIndex = 0,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var query = Query(new[] { BaseItemKind.Playlist }, PickerFields, new[] { ItemSortBy.SortName });
            query.Recursive = true;
            query.StartIndex = startIndex;
            query.Limit = limit;
            query.SearchTerm = string.IsNullOrWhiteSpace(searchTerm) ? null : searchTerm;
            return await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to list playlists from source server");
            return null;
        }
    }

    /// <summary>
    /// Lists a library's top level items, such as series, films, and albums, for the Library filter picker.
    /// </summary>
    /// <param name="libraryId">The source library to browse.</param>
    /// <param name="searchTerm">Text the item names must match, or null to browse.</param>
    /// <param name="startIndex">The index of the page's first item.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The page of items, or null when it could not be read.</returns>
    public async Task<BaseItemDtoQueryResult?> GetTopLevelLibraryItemsAsync(
        Guid libraryId,
        string? searchTerm = null,
        int startIndex = 0,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var searching = !string.IsNullOrWhiteSpace(searchTerm);

            // Search only works recursively, so it is limited to top level types.
            var kinds = searching
                ? new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.BoxSet, BaseItemKind.MusicAlbum, BaseItemKind.MusicArtist, BaseItemKind.AudioBook, BaseItemKind.Book }
                : new[] { BaseItemKind.Movie, BaseItemKind.Series, BaseItemKind.BoxSet, BaseItemKind.MusicAlbum, BaseItemKind.MusicArtist, BaseItemKind.Audio, BaseItemKind.Video, BaseItemKind.AudioBook, BaseItemKind.Book, BaseItemKind.Folder };
            var query = Query(kinds, new[] { ItemFields.Path, ItemFields.Overview, ItemFields.DateCreated }, new[] { ItemSortBy.SortName });
            query.ParentId = libraryId;
            query.StartIndex = startIndex;
            query.Limit = limit;
            query.Recursive = searching;
            query.SearchTerm = searching ? searchTerm : null;
            return await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to get top-level items from library {LibraryId}", libraryId);
            return null;
        }
    }

    /// <summary>
    /// Counts a library's media files without reading them.
    /// </summary>
    /// <param name="libraryId">The source library to count.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The count, or 0 when it could not be read for a reason other than an HTTP error.</returns>
    public async Task<int> GetLibraryItemCountAsync(Guid libraryId, CancellationToken cancellationToken = default)
    {
        try
        {
            var query = Query(MediaKinds);
            query.ParentId = libraryId;
            query.Recursive = true;
            query.Limit = 1;
            var result = await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);

            return result?.TotalRecordCount ?? 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !Answered(ex))
        {
            _logger.LogWarning(ex, "Failed to get item count for library {LibraryId}", libraryId);
            return 0;
        }
    }

    /// <summary>
    /// Reads one page of a library's item ids and paths, a cheap listing a scan uses to find what this server
    /// holds. Every failure throws, since a null read as the end would make later items look removed.
    /// </summary>
    /// <param name="libraryId">The source library to list.</param>
    /// <param name="includeTypes">The item kinds to list.</param>
    /// <param name="startIndex">The index of the page's first item.</param>
    /// <param name="limit">The page size.</param>
    /// <param name="changedSince">Only items saved since this time, or null for all.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The page the server answered with.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the server could not be asked or gave no answer.</exception>
    public async Task<BaseItemDtoQueryResult> GetLibraryItemPathsAsync(
        Guid libraryId,
        BaseItemKind[] includeTypes,
        int startIndex = 0,
        int limit = 1000,
        DateTime? changedSince = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(includeTypes);

        BaseItemDtoQueryResult? page;
        try
        {
            var query = Query(includeTypes, new[] { ItemFields.Path }, new[] { ItemSortBy.DateCreated, ItemSortBy.SortName, ItemSortBy.IndexNumber });
            query.ParentId = libraryId;
            query.Recursive = true;
            query.MinDateLastSaved = changedSince.HasValue ? UtcTime.AsUtc(changedSince.Value) : null;
            query.StartIndex = startIndex;
            query.Limit = limit;
            page = await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !Answered(ex))
        {
            throw new ReasonException(TranslationKeys.SourcePageFailed, ex, libraryId, startIndex, ReasonText.Of(ex));
        }

        return await WithPeerLinksAsync(page, cancellationToken).ConfigureAwait(false) ?? throw new ReasonException(TranslationKeys.SourcePageMissing, libraryId, startIndex);
    }

    /// <summary>
    /// Reads full details for a set of items in batches. Every failure throws, since a partial answer would
    /// make the missing items look removed from the source.
    /// </summary>
    /// <param name="ids">The source item ids to fetch.</param>
    /// <param name="fields">The fields to read for each item.</param>
    /// <param name="batchSize">How many ids go in one request.</param>
    /// <param name="cancellationToken">Cancels the fetch between and during batches.</param>
    /// <returns>The items the source returned.</returns>
    public async Task<List<BaseItemDto>> GetItemsByIdsAsync(
        IReadOnlyList<Guid> ids,
        ItemFields[] fields,
        int batchSize = 50,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        ArgumentNullException.ThrowIfNull(fields);

        var result = new List<BaseItemDto>();
        if (ids.Count == 0)
        {
            return result;
        }

        for (var i = 0; i < ids.Count; i += batchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = ids.Skip(i).Take(batchSize).ToArray();

            var query = Query(fields: fields);
            query.Ids.AddRange(chunk);
            query.Limit = chunk.Length;
            var response = await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);

            if (response?.Items != null)
            {
                await ApplyPeerLinksAsync(response.Items, cancellationToken).ConfigureAwait(false);
                result.AddRange(response.Items);
            }
        }

        return result;
    }

    /// <summary>
    /// Reads one item's details, throwing when the server cannot be asked. Null means only that the server
    /// holds no such item, so a caller can tell a gone item from an unreachable one.
    /// </summary>
    /// <param name="itemId">The source id of the item to read.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The item, or null when the server holds none by that id.</returns>
    public async Task<BaseItemDto?> FindItemDetailsAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var query = Query(fields: new[] { ItemFields.Path, ItemFields.DateCreated, ItemFields.MediaSources, ItemFields.MediaStreams, ItemFields.ProviderIds });
        query.Ids.Add(itemId);
        var result = await CatalogItemsAsync(query, cancellationToken).ConfigureAwait(false);
        await ApplyPeerLinksAsync(result?.Items, cancellationToken).ConfigureAwait(false);
        return result?.Items?.FirstOrDefault();
    }

    /// <summary>
    /// Says whether the server offers an item by its id, by reading the item's image list. Unlike a list by ids, this also finds a film's other version.
    /// </summary>
    /// <param name="itemId">The source id of the item.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns><c>true</c> when the server offers the item, and <c>false</c> when it answers that it offers none.</returns>
    /// <exception cref="HttpRequestException">Thrown when the server could not be asked or failed.</exception>
    public async Task<bool> HoldsItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _serverUrl + ImagesPath(itemId));
        using var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }

        response.EnsureSuccessStatusCode();
        return true;
    }

    /// <summary>Downloads an item's original file, as <see cref="DownloadFileFromAsync(Guid, long, string?, string?, CancellationToken)"/> does.</summary>
    /// <param name="itemId">The source id of the item whose file is downloaded.</param>
    /// <param name="from">The byte to start from, 0 for the whole file.</param>
    /// <param name="validator">The validator from the earlier answer, or null when there was none.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The download, saying where its bytes start.</returns>
    public Task<SourceDownload> DownloadFileFromAsync(Guid itemId, long from, string? validator, CancellationToken cancellationToken = default)
        => DownloadFileFromAsync(itemId, from, validator, null, cancellationToken);

    /// <summary>
    /// Downloads an item's file from the source server, from a byte offset when the source can resume it. The
    /// range is sent with the earlier answer's validator, so a file that changed since then comes back whole.
    /// </summary>
    /// <param name="itemId">The source id of the item whose file is downloaded.</param>
    /// <param name="from">The byte to start from, 0 for the whole file.</param>
    /// <param name="validator">The validator from the earlier answer, or null when there was none.</param>
    /// <param name="conversionId">The converted file to download, or null for the original.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The download, saying where its bytes start.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the download could not start, with the cause in the message.</exception>
    public async Task<SourceDownload> DownloadFileFromAsync(Guid itemId, long from, string? validator, string? conversionId, CancellationToken cancellationToken = default)
    {
        HttpResponseMessage? response = null;
        HttpRequestMessage? request = null;
        var ownershipTransferred = false;
        try
        {
            var url = _serverUrl + (conversionId is null ? FilePath(itemId) : ConvertedPath(itemId) + "/" + Uri.EscapeDataString(conversionId) + "/File");
            RangeConditionHeaderValue? ifRange = null;
            var resume = from > 0 && SourceDownload.TryParseIfRange(validator, out ifRange);
            request = new HttpRequestMessage(HttpMethod.Get, url);
            if (resume)
            {
                request.Headers.Range = new RangeHeaderValue(from, null);
                request.Headers.IfRange = ifRange;
            }

            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);

            // The file is shorter than the bytes kept, so it changed and starts over.
            if (resume && response.StatusCode == System.Net.HttpStatusCode.RequestedRangeNotSatisfiable)
            {
                DisposeQuiet(response);
                DisposeQuiet(request);
                response = null;
                request = null;
                ownershipTransferred = true;
                return await DownloadFileFromAsync(itemId, 0, null, conversionId, cancellationToken).ConfigureAwait(false);
            }

            response.EnsureSuccessStatusCode();

            var range = response.Content.Headers.ContentRange;
            var offset = resume && response.StatusCode == System.Net.HttpStatusCode.PartialContent && range?.From == from ? from : 0;
            if (response.StatusCode == System.Net.HttpStatusCode.PartialContent && offset == 0)
            {
                throw new ReasonException(TranslationKeys.SourceWrongRange, range);
            }

            var contentLength = response.Content.Headers.ContentLength;
            var total = offset > 0 ? range?.Length ?? (contentLength + offset) : contentLength;
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var wrapper = new ResponseDisposingStream(stream, response, request);
            ownershipTransferred = true;
            return new SourceDownload(wrapper, contentLength, total, offset, SourceDownload.ValidatorOf(response));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new ReasonException(TranslationKeys.SourceDownloadFailed, ex, itemId, ReasonText.Of(ex));
        }
        finally
        {
            if (!ownershipTransferred)
            {
                DisposeQuiet(response);
                DisposeQuiet(request);
            }
        }
    }

    /// <summary>
    /// Lists an item's external subtitle files, the companions this server copies. A failure to read the item
    /// throws, so an empty list always means the source has none.
    /// </summary>
    /// <param name="itemId">The source id of the item whose subtitles are listed.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The subtitle files, empty when the item has none or the source holds no such item.</returns>
    public async Task<List<CompanionFileInfo>> GetCompanionFilesAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var companions = new List<CompanionFileInfo>();

        var item = await FindItemDetailsAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (item?.MediaSources == null || item.MediaSources.Count == 0)
        {
            return companions;
        }

        var mediaSource = item.MediaSources.FirstOrDefault();
        if (mediaSource?.MediaStreams == null)
        {
            return companions;
        }

        var skippedNonSubtitle = 0;
        foreach (var stream in mediaSource.MediaStreams)
        {
            if (stream.IsExternal != true || string.IsNullOrEmpty(stream.Path))
            {
                continue;
            }

            // Only subtitles are copied beside a file.
            if (stream.Type != MediaStream_Type.Subtitle)
            {
                skippedNonSubtitle++;
                continue;
            }

            companions.Add(new CompanionFileInfo
            {
                SourcePath = stream.Path!,
                FileName = Path.GetFileName(stream.Path)!,
                Language = stream.Language,
                Codec = stream.Codec,
                IsExternal = true,
                StreamIndex = stream.Index ?? 0,
                MediaSourceId = mediaSource.Id ?? itemId.ToString("N")
            });
        }

        if (skippedNonSubtitle > 0)
        {
            _logger.LogDebug(
                "Item {ItemId} has {Count} external non-subtitle stream(s), such as audio, which are not copied. Skipping",
                itemId, skippedNonSubtitle);
        }

        return companions;
    }

    /// <summary>
    /// Downloads an external subtitle file as it is on the source.
    /// </summary>
    /// <param name="itemId">The source id of the item the subtitle belongs to.</param>
    /// <param name="companion">The subtitle stream to download.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The subtitle's content, or null when it could not be downloaded.</returns>
    public async Task<Stream?> DownloadCompanionFileAsync(Guid itemId, CompanionFileInfo companion, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(companion);
        HttpResponseMessage? response = null;
        HttpRequestMessage? request = null;
        var ownershipTransferred = false;
        try
        {
            var url = _serverUrl + CompanionPath(itemId, companion.StreamIndex);
            request = new HttpRequestMessage(HttpMethod.Get, url);

            response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var wrapper = new ResponseDisposingStream(stream, response, request);
            ownershipTransferred = true;
            return wrapper;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to download companion subtitle {FilePath} (stream {Index}) for {ItemId}", FormatUtilities.SanitizeForLog(companion.SourcePath), companion.StreamIndex, itemId);
            return null;
        }
        finally
        {
            if (!ownershipTransferred)
            {
                DisposeQuiet(response);
                DisposeQuiet(request);
            }
        }
    }

    /// <summary>How a page loop treats an answer with no items.</summary>
    private enum PageEnd
    {
        /// <summary>An empty page ends the list. A missing answer ends it too.</summary>
        NullOrEmptyEnds,

        /// <summary>An empty page ends the list. The fetch throws for a missing answer.</summary>
        EmptyEnds
    }

    /// <summary>
    /// Walks a paged listing until an empty page, a short page, or the reported total. With
    /// <paramref name="describeShift"/> set, it throws when the fetched count differs from the first total,
    /// which means the listing changed and an item may have been skipped.
    /// </summary>
    /// <param name="fetchPage">Fetches one page from a start index and size, and owns its error handling.</param>
    /// <param name="pageSize">The page size.</param>
    /// <param name="onItem">Handles each item, in order. It may throw to abort the walk.</param>
    /// <param name="end">How an answer with no items is read.</param>
    /// <param name="describeShift">Describes a changed listing from the expected and fetched counts as kept text, or null to skip the check.</param>
    /// <param name="cancellationToken">Cancels the walk between pages.</param>
    /// <param name="stopAtTotal">Whether reaching the reported total ends the walk before a short page does.</param>
    /// <returns>A task that completes when the walk ends.</returns>
    private static async Task PageThroughAsync(
        Func<int, int, CancellationToken, Task<BaseItemDtoQueryResult?>> fetchPage,
        int pageSize,
        Action<BaseItemDto> onItem,
        PageEnd end,
        Func<int, int, string>? describeShift,
        CancellationToken cancellationToken,
        bool stopAtTotal = true)
    {
        var startIndex = 0;
        var rawFetched = 0;
        int? expectedTotal = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = await fetchPage(startIndex, pageSize, cancellationToken).ConfigureAwait(false);
            if (page?.Items is null || page.Items.Count == 0)
            {
                if (page is null && end == PageEnd.EmptyEnds)
                {
                    throw new ReasonException(TranslationKeys.SourcePageMissingAt, startIndex);
                }

                break;
            }

            expectedTotal ??= page.TotalRecordCount;
            rawFetched += page.Items.Count;
            foreach (var item in page.Items)
            {
                onItem(item);
            }

            if (page.Items.Count < pageSize
                || (stopAtTotal && page.TotalRecordCount.HasValue && startIndex + page.Items.Count >= page.TotalRecordCount.Value))
            {
                break;
            }

            startIndex += page.Items.Count;
        }

        if (describeShift is not null && expectedTotal.HasValue && rawFetched != expectedTotal.Value)
        {
            throw ReasonException.FromReason(describeShift(expectedTotal.Value, rawFetched));
        }
    }
}
