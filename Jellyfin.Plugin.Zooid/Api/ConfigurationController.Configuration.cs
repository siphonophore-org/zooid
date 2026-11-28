using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes that browse a connected server while a server entry is set up.
/// </summary>
public partial class ConfigurationController
{
    /// <summary>
    /// Lists the libraries a connected server offers this one.
    /// </summary>
    /// <param name="request">The saved server entry to ask.</param>
    /// <param name="cancellationToken">Cancels the call to the other server.</param>
    /// <returns>The libraries, or 400 with the reason.</returns>
    [HttpPost("GetSourceLibraries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<List<LibraryDto>>> GetSourceLibraries(
        [FromBody] TestConnectionRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var server = _configManager.Configuration.FindServer(request.ServerKey);
        if (server is null || !server.IsConfigured)
        {
            return BadRequest(Text(TranslationKeys.ErrorServerNotConfigured));
        }

        try
        {
            using var client = _clientFactory.Create(server);
            var libraries = await client.GetLibrariesAsync(cancellationToken).ConfigureAwait(false);

            return Ok(libraries.Select(l => new LibraryDto
            {
                Id = l.ItemId ?? string.Empty,
                Name = l.Name ?? string.Empty,
                Locations = l.Locations?.ToList() ?? new List<string>()
            }).ToList());
        }
        // The factory refused the entry, and the page shows its reason.
        catch (ArgumentException ex)
        {
            return BadRequest(ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            _logger.LogError(ex, "Failed to get libraries from source server");
            return BadRequest(Text(TranslationKeys.ErrorConnectSeeLog));
        }
    }

    /// <summary>
    /// Lists the top level items of a source library, or its collections or playlists, for the Library filter picker.
    /// </summary>
    /// <param name="libraryId">The ID of the library on the source.</param>
    /// <param name="serverKey">The key of the server entry to browse, which defaults to the first source.</param>
    /// <param name="search">Narrows the list to names that match, when given.</param>
    /// <param name="startIndex">The index of the first item of the page.</param>
    /// <param name="limit">The most items one page holds, clamped to 200.</param>
    /// <param name="skip">Alias for <paramref name="startIndex"/>, used when present.</param>
    /// <param name="take">Alias for <paramref name="limit"/>, used when present.</param>
    /// <param name="collections">Whether to browse the server's collections instead of a library.</param>
    /// <param name="playlists">Whether to browse the server's playlists instead of a library.</param>
    /// <param name="cancellationToken">Cancels the calls to the other server.</param>
    /// <returns>A page of top level items, or 400 with the reason.</returns>
    [HttpGet("SourceLibraryItems")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<SourceLibraryItemsResponse>> GetSourceLibraryItems(
        [FromQuery] string libraryId,
        [FromQuery] string? serverKey = null,
        [FromQuery] string? search = null,
        [FromQuery] int startIndex = 0,
        [FromQuery] int limit = 50,
        [FromQuery] int? skip = null,
        [FromQuery] int? take = null,
        [FromQuery] bool collections = false,
        [FromQuery] bool playlists = false,
        CancellationToken cancellationToken = default)
    {
        if (!collections && !playlists && string.IsNullOrWhiteSpace(libraryId))
        {
            return BadRequest(Text(TranslationKeys.ErrorSelectLibrary));
        }

        startIndex = Math.Max(0, startIndex);
        limit = Math.Clamp(limit, 1, 200);
        if (skip.HasValue)
        {
            skip = Math.Max(0, skip.Value);
        }

        if (take.HasValue)
        {
            take = Math.Clamp(take.Value, 1, 200);
        }

        var server = _configManager.Configuration.ResolveServer(serverKey);
        if (server is null || !server.IsConfigured)
        {
            return BadRequest(Text(TranslationKeys.ErrorServerNotConfigured));
        }

        if (!collections && !playlists && !Guid.TryParse(libraryId, out _))
        {
            return BadRequest(Text(TranslationKeys.ErrorLibraryIdInvalid));
        }

        try
        {
            using var client = _clientFactory.Create(server);

            var result = collections
                ? await client.GetCollectionsAsync(
                    search,
                    skip ?? startIndex,
                    take ?? limit,
                    cancellationToken).ConfigureAwait(false)
                : playlists
                    ? await client.GetPlaylistsAsync(
                        search,
                        skip ?? startIndex,
                        take ?? limit,
                        cancellationToken).ConfigureAwait(false)
                    : await client.GetTopLevelLibraryItemsAsync(
                        Guid.Parse(libraryId),
                        search,
                        skip ?? startIndex,
                        take ?? limit,
                        cancellationToken).ConfigureAwait(false);

            if (result?.Items == null)
            {
                return Ok(new SourceLibraryItemsResponse { Items = new List<SourceLibraryItemDto>(), TotalCount = 0 });
            }

            var items = result.Items.Select(item => new SourceLibraryItemDto
            {
                Id = item.Id?.ToString("N") ?? string.Empty,
                Name = item.Name ?? string.Empty,
                Year = item.ProductionYear,
                Overview = item.Overview,
                Path = item.Path ?? string.Empty,
                Type = item.Type?.ToString()
            }).ToList();

            return Ok(new SourceLibraryItemsResponse
            {
                Items = items,
                TotalCount = result.TotalRecordCount ?? items.Count
            });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to get source files for library {LibraryId}", SanitizeForLog(libraryId));
            return BadRequest(Text(TranslationKeys.ErrorLoadServerItems));
        }
    }
}
