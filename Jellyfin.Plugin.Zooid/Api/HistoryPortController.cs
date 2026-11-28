using System;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Export;
using Jellyfin.Plugin.Zooid.Services.Export;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The Troubleshooting page's one-time export and import of users and watch history.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("Zooid/History")]
[Produces(MediaTypeNames.Application.Json)]
public class HistoryPortController : ControllerBase
{
    private readonly HistoryPorter _porter;

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryPortController"/> class.
    /// </summary>
    /// <param name="porter">Exports and imports.</param>
    public HistoryPortController(HistoryPorter porter)
    {
        ArgumentNullException.ThrowIfNull(porter);
        _porter = porter;
    }

    /// <summary>
    /// Exports every user and their watch history.
    /// </summary>
    /// <returns>The export, as a file to save.</returns>
    [HttpGet("Export")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<HistoryExport> Export()
    {
        Response.Headers.ContentDisposition = "attachment; filename=\"zooid-history.json\"";
        return Ok(_porter.Export());
    }

    /// <summary>
    /// Imports an export from another server.
    /// </summary>
    /// <param name="export">The export.</param>
    /// <param name="cancellationToken">Cancels the import.</param>
    /// <returns>What the import did, or 400 for an export from another version.</returns>
    [HttpPost("Import")]
    [RequestSizeLimit(256 * 1024 * 1024)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ImportReport>> Import([FromBody] HistoryExport export, CancellationToken cancellationToken)
    {
        try
        {
            return Ok(await _porter.ImportAsync(export, cancellationToken).ConfigureAwait(false));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }
}
