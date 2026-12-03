using System;
using System.Collections.Generic;
using System.Linq;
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
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.Manage;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes this server's manager reads and changes its cache settings and connections through, and the route a
/// connection says whether it names this server as its manager on. Only the connection named under Manager may manage.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Manage")]
[Produces(MediaTypeNames.Application.Json)]
public class ZooidManageController : ControllerBase
{
    private readonly IPluginConfigurationManager _config;
    private readonly ConnectionBook _book;
    private readonly ILibraryManager _libraries;
    private readonly IUserManager _users;
    private readonly LinkCache _cache;
    private readonly PoolAllowance _allowance;
    private readonly ISourceServerClientFactory _clients;
    private readonly ILogger<ZooidManageController> _logger;

    /// <summary>The type of the Activity page entry written when this server's manager changes it.</summary>
    public const string ManagedActivityType = "Zooid.ManagedChanged";

    /// <summary>
    /// Initializes a new instance of the <see cref="ZooidManageController"/> class.
    /// </summary>
    /// <param name="config">Reads and saves the settings.</param>
    /// <param name="book">Says which connection is the manager.</param>
    /// <param name="libraries">Lists this server's libraries.</param>
    /// <param name="users">Lists this server's users.</param>
    /// <param name="cache">Gives the pool cache.</param>
    /// <param name="allowance">Counts this month's pool data.</param>
    /// <param name="clients">Builds a client for a connection, to read the libraries it offers.</param>
    /// <param name="logger">Writes log entries.</param>
    public ZooidManageController(IPluginConfigurationManager config, ConnectionBook book, ILibraryManager libraries, IUserManager users, LinkCache cache, PoolAllowance allowance, ISourceServerClientFactory clients, ILogger<ZooidManageController> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(allowance);
        ArgumentNullException.ThrowIfNull(clients);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _book = book;
        _libraries = libraries;
        _users = users;
        _cache = cache;
        _allowance = allowance;
        _clients = clients;
        _logger = logger;
    }

    /// <summary>Answers this server's cache settings, pool cache, connections, libraries, and users to its manager.</summary>
    /// <returns>What the manager sees, or 403 for any other caller.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult<ManagedServer> Get()
    {
        if (Manager() is not { } manager)
        {
            return NotManaged();
        }

        var config = _config.Configuration;
        return new ManagedServer
        {
            Name = _config.LocalServerName,
            ManagerServerId = manager.PeerId,
            Cache = ManagedSettings.CacheOf(config),
            Pool = PoolSummaries.Of(_cache, _allowance),
            Servers = config.Servers.Where(s => s.Identity?.Accepted == true).ToList(),
            DefaultOfferedLibraryIds = config.DefaultOfferedLibraryIds.ToList(),
            Libraries = Libraries(),
            Users = _users.GetUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).Select(u => new ManagedUser { Id = u.Id.ToString("N"), Name = u.Username }).ToList()
        };
    }

    /// <summary>Saves the manager's cache settings here.</summary>
    /// <param name="cache">The cache settings.</param>
    /// <returns>204, 400 with no body, or 403 for any caller but the manager.</returns>
    [HttpPost("Cache")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult SaveCache([FromBody] ManagedCacheSettings cache)
    {
        if (Manager() is not { } manager)
        {
            return NotManaged();
        }

        if (cache is null)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.ManageBodyRequired));
        }

        lock (ConfigurationSaveLock.Sync)
        {
            _config.ReplaceConfiguration(ManagedSettings.WithCache(_config.Configuration, cache));
        }

        _logger.LogInformation("Saved the cache settings '{Manager}' changed as this server's manager", FormatUtilities.SanitizeForLog(manager.DisplayName));
        Record(language => StolonTranslations.Format(TranslationKeys.ActivityManagedCacheOverview, language, manager.DisplayName));
        return NoContent();
    }

    /// <summary>Saves the manager's edit of one of this server's connections.</summary>
    /// <param name="serverId">The connection's server ID.</param>
    /// <param name="edit">The edit.</param>
    /// <returns>204, 400 with no body, 403 for any caller but the manager, or 404 when no such connection is here.</returns>
    [HttpPost("Connections/{serverId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult SaveConnection(string serverId, [FromBody] ManagedConnectionEdit edit)
    {
        if (Manager() is not { } manager)
        {
            return NotManaged();
        }

        if (edit is null)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.ManageBodyRequired));
        }

        var libraries = Libraries()
            .GroupBy(l => ManagedSettings.Normal(l.Id), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.SelectMany(l => l.Locations).ToList(), StringComparer.Ordinal);
        var userIds = _users.GetUsers().Select(u => ManagedSettings.Normal(u.Id.ToString("N"))).ToHashSet(StringComparer.Ordinal);
        lock (ConfigurationSaveLock.Sync)
        {
            if (ManagedSettings.WithConnection(_config.Configuration, serverId, edit, manager.PeerId, libraries, userIds) is not { } updated)
            {
                return NotFound(ReasonText.Of(TranslationKeys.ManageNoConnection));
            }

            _config.ReplaceConfiguration(updated);
        }

        _logger.LogInformation("Saved the connection {Server} '{Manager}' changed as this server's manager", FormatUtilities.SanitizeForLog(serverId), FormatUtilities.SanitizeForLog(manager.DisplayName));
        var changed = _book.Find(serverId)?.DisplayName ?? serverId;
        Record(language => StolonTranslations.Format(TranslationKeys.ActivityManagedConnectionOverview, language, manager.DisplayName, changed));
        return NoContent();
    }

    /// <summary>Lists the libraries one of this server's connections offers it, for the manager's library mappings.</summary>
    /// <param name="serverId">The connection's server ID.</param>
    /// <param name="cancellationToken">Cancels the call to that connection.</param>
    /// <returns>The libraries, 403 for any caller but the manager, 404 when no such connection is here, or 502 when it did not answer.</returns>
    [HttpGet("Connections/{serverId}/Libraries")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult<List<LibraryDto>>> ConnectionLibraries(string serverId, CancellationToken cancellationToken)
    {
        if (Manager() is null)
        {
            return NotManaged();
        }

        if (_book.Find(serverId) is not { IsConfigured: true } server)
        {
            return NotFound(ReasonText.Of(TranslationKeys.ManageNoConnection));
        }

        try
        {
            using var client = _clients.Create(server);
            var libraries = await client.GetLibrariesAsync(cancellationToken).ConfigureAwait(false);
            return libraries.Select(l => new LibraryDto { Id = l.ItemId ?? string.Empty, Name = l.Name ?? string.Empty, Locations = l.Locations?.ToList() ?? new List<string>() }).ToList();
        }
        catch (Exception ex) when (ex is ArgumentException or HttpRequestException or System.Text.Json.JsonException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Could not read the libraries '{Server}' offers for this server's manager", FormatUtilities.SanitizeForLog(server.DisplayName));
            return StatusCode(StatusCodes.Status502BadGateway, ReasonText.Of(TranslationKeys.ErrorLoadTheirLibraries));
        }
    }

    /// <summary>Takes a connection's word on whether it names this server as its manager.</summary>
    /// <param name="notice">Whether this server manages the caller.</param>
    /// <returns>204, 400 with no body, or 403 for a caller that is not a connection.</returns>
    [HttpPost("Notice")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public ActionResult Notice([FromBody] ManageNotice notice)
    {
        if (ZooidCaller.Entry(HttpContext) is not { Identity.Accepted: true } caller)
        {
            return StatusCode(StatusCodes.Status403Forbidden);
        }

        if (notice is null)
        {
            return BadRequest(ReasonText.Of(TranslationKeys.ManageBodyRequired));
        }

        ManagedMarks.Mark(_config, caller.PeerId, notice.Manages, _logger);
        return NoContent();
    }

    /// <summary>The calling connection when it is this server's manager, or null.</summary>
    private SourceServer? Manager()
        => ZooidCaller.Entry(HttpContext) is { IsEnabled: true, Identity.Accepted: true } entry && _book.IsManager(entry.PeerId) ? entry : null;

    /// <summary>Writes an Activity page entry for a change the manager made here, in the server's language.</summary>
    private void Record(Func<string?, string> overview)
    {
        if (HttpContext?.RequestServices?.GetService(typeof(ActivityLogger)) is not ActivityLogger activity)
        {
            return;
        }

        var language = HttpContext.RequestServices.GetService(typeof(MediaBrowser.Controller.Configuration.IServerConfigurationManager)) is MediaBrowser.Controller.Configuration.IServerConfigurationManager server
            ? StolonTranslations.ServerLanguage(server)
            : null;
        activity.Log(StolonTranslations.Get(TranslationKeys.ActivityManagedName, language), ManagedActivityType, ActivityText.Sentence(overview(language)));
    }

    private ObjectResult NotManaged() => StatusCode(StatusCodes.Status403Forbidden, ReasonText.Of(TranslationKeys.ManageNotManager));

    private List<LibraryDto> Libraries()
        => _libraries.GetVirtualFolders().Select(f => new LibraryDto { Id = f.ItemId ?? string.Empty, Name = f.Name ?? string.Empty, Locations = f.Locations?.ToList() ?? new List<string>() }).ToList();
}
