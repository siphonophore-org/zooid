using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Manage;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes the Connections page manages a connection through, when that connection names this server as its
/// manager. Each one asks the managed server over a signed call, and answers what it said.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("Zooid/Managed")]
[Produces(MediaTypeNames.Application.Json)]
public class ManagedController : ControllerBase
{
    private readonly IPluginConfigurationManager _config;
    private readonly ConnectionBook _book;
    private readonly ISourceServerClientFactory _clients;
    private readonly ILogger<ManagedController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ManagedController"/> class.
    /// </summary>
    /// <param name="config">Records which connections name this server as their manager.</param>
    /// <param name="book">Finds the connection.</param>
    /// <param name="clients">Builds a client for the managed server.</param>
    /// <param name="logger">Writes log entries.</param>
    public ManagedController(IPluginConfigurationManager config, ConnectionBook book, ISourceServerClientFactory clients, ILogger<ManagedController> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _book = book;
        _clients = clients;
        _logger = logger;
    }

    /// <summary>Reads what a managed server shows this server.</summary>
    /// <param name="serverId">The managed server's ID.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>What it shows, 403 when it does not name this server as its manager, 404 for no such connection, or 502 when it failed.</returns>
    [HttpGet("{serverId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public Task<ActionResult<ManagedServer>> Get(string serverId, CancellationToken cancellationToken)
        => Call<ManagedServer>(serverId, async client =>
        {
            var managed = await client.GetManagedAsync(cancellationToken).ConfigureAwait(false);
            ManagedMarks.Mark(_config, serverId, managed is not null, _logger);
            return managed is null ? NotManaged() : managed;
        }, cancellationToken);

    /// <summary>Saves a managed server's cache settings.</summary>
    /// <param name="serverId">The managed server's ID.</param>
    /// <param name="cache">The cache settings.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>204, 404 for no such connection, or 502 with the managed server's reason.</returns>
    [HttpPost("{serverId}/Cache")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> SaveCache(string serverId, [FromBody] ManagedCacheSettings cache, CancellationToken cancellationToken)
        => (await Call<object>(serverId, async client =>
        {
            await client.SaveManagedCacheAsync(cache, cancellationToken).ConfigureAwait(false);
            return NoContent();
        }, cancellationToken).ConfigureAwait(false)).Result!;

    /// <summary>Saves an edit of one of a managed server's connections.</summary>
    /// <param name="serverId">The managed server's ID.</param>
    /// <param name="peerId">The connection's server ID there.</param>
    /// <param name="edit">The edit.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>204, 404 for no such connection here, or 502 with the managed server's reason.</returns>
    [HttpPost("{serverId}/Connections/{peerId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> SaveConnection(string serverId, string peerId, [FromBody] ManagedConnectionEdit edit, CancellationToken cancellationToken)
        => (await Call<object>(serverId, async client =>
        {
            await client.SaveManagedConnectionAsync(peerId, edit, cancellationToken).ConfigureAwait(false);
            return NoContent();
        }, cancellationToken).ConfigureAwait(false)).Result!;

    /// <summary>Lists the libraries one of a managed server's connections offers it.</summary>
    /// <param name="serverId">The managed server's ID.</param>
    /// <param name="peerId">The connection's server ID there.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The libraries, 404 for no such connection here, or 502 with the managed server's reason.</returns>
    [HttpGet("{serverId}/Connections/{peerId}/Libraries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public Task<ActionResult<List<LibraryDto>>> ConnectionLibraries(string serverId, string peerId, CancellationToken cancellationToken)
        => Call(serverId, async client => (ActionResult<List<LibraryDto>>)await client.GetManagedLibrariesAsync(peerId, cancellationToken).ConfigureAwait(false), cancellationToken);

    /// <summary>Runs one call on a managed server, and turns a failure into 502 with its reason.</summary>
    private async Task<ActionResult<T>> Call<T>(string serverId, Func<SourceServerClient, Task<ActionResult<T>>> call, CancellationToken cancellationToken)
    {
        if (_book.Find(serverId) is not { IsEnabled: true, IsConfigured: true } server)
        {
            return NotFound(ReasonText.Read(ReasonText.Of(TranslationKeys.ManageNoConnection), Language));
        }

        try
        {
            using var client = _clients.Create(server);
            return await call(client).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException || ex.IsUnreachable(cancellationToken))
        {
            _logger.LogWarning(ex, "Could not manage '{Server}'", FormatUtilities.SanitizeForLog(server.DisplayName));
            return StatusCode(StatusCodes.Status502BadGateway, ReasonText.Read(ReasonText.Of(ex), Language));
        }
    }

    private ObjectResult NotManaged() => StatusCode(StatusCodes.Status403Forbidden, ReasonText.Read(ReasonText.Of(TranslationKeys.ManageNotManaged), Language));

    private string Language => HttpContext is null ? StolonTranslations.FallbackLanguage : StolonTranslations.RequestLanguage(Request);
}
