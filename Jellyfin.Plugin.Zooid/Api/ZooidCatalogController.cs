using System;
using System.Collections.Generic;
using System.Net.Mime;
using Jellyfin.Plugin.Zooid.Models.Catalog;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Services.Connections;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The catalog routes connections read this server's offered libraries through, in place of Jellyfin's own API.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Catalog")]
[Produces(MediaTypeNames.Application.Json)]
public class ZooidCatalogController : ControllerBase
{
    private readonly CatalogService _catalog;
    private readonly ConnectionBook _book;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidCatalogController"/> class.
    /// </summary>
    /// <param name="catalog">Reads the offered libraries.</param>
    /// <param name="book">Finds the calling connection's entry.</param>
    public ZooidCatalogController(CatalogService catalog, ConnectionBook book)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(book);
        _catalog = catalog;
        _book = book;
    }

    /// <summary>
    /// Lists the libraries offered to the calling connection.
    /// </summary>
    /// <returns>The libraries.</returns>
    [HttpGet("Libraries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<VirtualFolderInfo>> Libraries()
    {
        var server = Caller();
        return server is null ? StatusCode(StatusCodes.Status403Forbidden) : Ok(_catalog.Libraries(server));
    }

    /// <summary>
    /// Reads one page of items from the libraries offered to the calling connection.
    /// </summary>
    /// <param name="query">The question.</param>
    /// <returns>The page, in the shape Jellyfin's own item API returns.</returns>
    [HttpPost("Items")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<QueryResult<BaseItemDto>> Items([FromBody] CatalogQuery query)
    {
        var server = Caller();
        return server is null ? StatusCode(StatusCodes.Status403Forbidden) : Ok(_catalog.Items(server, query));
    }

    private Models.Configuration.SourceServer? Caller()
    {
        var connection = ZooidSignedFilter.ConnectionOf(HttpContext);
        return connection is null ? null : _book.Find(connection.ServerId);
    }
}
