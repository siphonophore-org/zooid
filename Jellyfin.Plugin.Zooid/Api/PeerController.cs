using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Services.Peer;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Siphonophore.Stolon;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes another server's Zooid calls. Every request is signed by an accepted connection, and reads only what that connection is offered.
/// </summary>
[ApiController]
[AllowAnonymous]
[ZooidSigned]
[Route("Zooid/Peer")]
[RequestSizeLimit(MaxRequestBytes)]
[Produces(MediaTypeNames.Application.Json)]
public partial class PeerController : ControllerBase
{
    private readonly IPluginConfigurationManager _configManager;
    private readonly IdentityStore _identity;
    private readonly InboundHintStore _inbound;
    private readonly VersionStore _versions;
    private readonly InboundHintWorker _inboundWorker;
    private readonly OutboundHintWorker _outboundWorker;
    private readonly ISourceServerClientFactory _clientFactory;
    private readonly HintTriage _triage;
    private readonly PeerItemLookup _lookup;
    private readonly ILogger<PeerController> _logger;

    /// <summary>
    /// The largest body a peer route reads, which fits the fullest batch of hints with room to spare.
    /// </summary>
    public const long MaxRequestBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Initializes a new instance of the <see cref="PeerController"/> class.
    /// </summary>
    /// <param name="configManager">Reads and saves the plugin settings.</param>
    /// <param name="identity">Gives this server's ID.</param>
    /// <param name="inbound">Holds the hints peers sent that are not yet applied.</param>
    /// <param name="outbound">Holds the hints owed to peers, which these routes do not read.</param>
    /// <param name="versions">Reads the stamp an object carries.</param>
    /// <param name="inboundWorker">Applies received hints, and is woken when one is queued.</param>
    /// <param name="outboundWorker">Removes the hints a peer reports done.</param>
    /// <param name="clientFactory">Builds the client for another server.</param>
    /// <param name="triage">Decides what to do with each inbound hint.</param>
    /// <param name="lookup">Finds this server's item for a peer's description of one.</param>
    /// <param name="logger">Writes log entries.</param>
    public PeerController(
        IPluginConfigurationManager configManager,
        IdentityStore identity,
        InboundHintStore inbound,
        OutboundHintStore outbound,
        VersionStore versions,
        InboundHintWorker inboundWorker,
        OutboundHintWorker outboundWorker,
        ISourceServerClientFactory clientFactory,
        HintTriage triage,
        PeerItemLookup lookup,
        ILogger<PeerController> logger)
    {
        _triage = triage;
        _lookup = lookup;
        _configManager = configManager;
        _identity = identity;
        _inbound = inbound;
        _versions = versions;
        _inboundWorker = inboundWorker;
        _outboundWorker = outboundWorker;
        _clientFactory = clientFactory;
        _logger = logger;
    }

    /// <summary>
    /// Describes what this server can negotiate, so a caller can tell a missing plugin from a missing feature before it queues work.
    /// </summary>
    /// <returns>This server's protocol versions, accepted kinds, and features.</returns>
    [HttpGet("Capabilities")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PeerCapabilities> GetCapabilities()
    {
        return Ok(new PeerCapabilities
        {
            ServerId = _identity.ServerId(),
            PluginVersion = _configManager.PluginVersion,
            ProtocolVersion = HintProtocol.ProtocolVersion,
            MinProtocolVersion = HintProtocol.MinProtocolVersion,
            Accepts = HintProtocol.AcceptedKinds(_configManager.Configuration).Select(k => k.ToString()).ToList(),
            Features = Services.Links.LinkFeature.Offered(_configManager.Configuration) ? new List<string> { Services.Links.LinkFeature.Name } : new List<string>(),
            ServerTime = DateTime.UtcNow
        });
    }

    /// <summary>
    /// Finds the entry of the connection that signed the request. The ID a request names is not trusted, since the signature says who sent it.
    /// </summary>
    /// <param name="senderServerId">The ID the request names, which is ignored.</param>
    /// <returns>The entry, or the refusal to send back.</returns>
    private (Models.Configuration.SourceServer? Entry, ActionResult? Refusal) Sender(string? senderServerId)
    {
        _ = senderServerId;
        var entry = ZooidCaller.Entry(HttpContext);
        if (entry is null)
        {
            return (null, StatusCode(StatusCodes.Status403Forbidden));
        }

        // This server skips a disabled entry, so it takes nothing from it either.
        if (!entry.IsEnabled)
        {
            return (null, Conflict($"server {entry.DisplayName} is disabled on this server"));
        }

        return (entry, null);
    }

    /// <summary>
    /// Receives hints from a peer that this server lists as Pull or Sync, and answers each with a code.
    /// Queued and NoLocalItem are stored, and any other code tells the sender to stop trying.
    /// </summary>
    /// <param name="request">The sender's ID and its batch of hints.</param>
    /// <returns>One result per hint.</returns>
    [HttpPost("Queue")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<QueueResponse> Queue([FromBody] QueueRequest request)
    {
        if (request is null || request.Items is null || string.IsNullOrWhiteSpace(request.SenderServerId))
        {
            return BadRequest("A request body with SenderServerId and Items is required.");
        }

        if (request.Items.Count > HintProtocol.MaxHintsPerRequest)
        {
            return BadRequest($"At most {HintProtocol.MaxHintsPerRequest} hints per request.");
        }

        var (origin, refusal) = Sender(request.SenderServerId);
        if (origin is null)
        {
            return refusal!;
        }

        // The signature says who sent the batch, so a batch naming anyone else is refused.
        var senderId = origin.PeerId;
        if (!string.Equals(request.SenderServerId, senderId, StringComparison.OrdinalIgnoreCase))
        {
            return StatusCode(StatusCodes.Status403Forbidden, "the batch names a sender other than the connection that signed it");
        }

        if (!origin.Pulls)
        {
            return Conflict($"server {origin.DisplayName} is not configured on this server as a Pull or Sync server, so its changes cannot be pulled");
        }

        // The sender matches answers by ID, so a hint without one fails the request.
        if (request.Items.Any(h => h is null || string.IsNullOrWhiteSpace(h.HintId) || h.HintId.Length > HintTriage.MaxIdLength))
        {
            return BadRequest($"Every hint needs a HintId of at most {HintTriage.MaxIdLength} characters.");
        }

        // A full queue answers busy, so the sender waits and no row is dropped.
        if (_inbound.CountForOrigin(senderId) >= HintProtocol.MaxPendingPerPeer)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable, $"this server already holds {HintProtocol.MaxPendingPerPeer} hints from {origin.DisplayName}. Send again later");
        }

        var response = new QueueResponse();
        var now = DateTime.UtcNow;
        var parkedAny = false;
        foreach (var hint in request.Items)
        {
            var assessment = _triage.Assess(origin, hint, senderId, now);
            response.Items.Add(new QueueResult { HintId = hint.HintId, Code = assessment.Code, Reason = assessment.Reason });
            if (!assessment.Keep)
            {
                continue;
            }

            var row = InboundHint.FromHint(hint, now);
            if (assessment.ParkKey is not null)
            {
                row.ParkedPath = assessment.ParkKey;
                row.NextAttempt = now + HintProtocol.ParkWindow;
                row.LastError = assessment.Reason;
            }

            _inbound.Enqueue(row);
            if (assessment.ParkKey is not null)
            {
                parkedAny = true;
                if (_triage.Present(assessment.ParkKey, hint.Kind == HintKind.People ? hint.Key : null))
                {
                    _inbound.WakeParked(assessment.ParkKey, DateTime.UtcNow);
                    response.Items[^1].Code = HintCode.Queued;
                }
            }
        }

        if (parkedAny)
        {
            _inbound.TrimParked(senderId, HintProtocol.MaxPendingPerPeer);
        }

        if (response.Items.Any(r => r.Code == HintCode.Queued))
        {
            _inboundWorker.Wake();
        }

        return Ok(response);
    }

    /// <summary>A peer reports hints this server sent it as done. The matching outbound rows are removed.</summary>
    /// <param name="request">The sender's ID and the hints it finished.</param>
    /// <returns>How many rows were removed.</returns>
    [HttpPost("Complete")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<object> Complete([FromBody] CompleteRequest request)
    {
        if (request is null || request.Items is null)
        {
            return BadRequest("A request body with SenderServerId and Items is required.");
        }

        var (peer, refusal) = Sender(request.SenderServerId);
        if (peer is null)
        {
            return refusal!;
        }

        if (request.Items.Count > HintProtocol.MaxHintsPerRequest || request.Items.Any(i => i is null))
        {
            return BadRequest($"At most {HintProtocol.MaxHintsPerRequest} completions per request, none of them null.");
        }

        var removed = _outboundWorker.Complete(peer, request.Items);
        return Ok(new { Removed = removed });
    }

    /// <summary>Lists the hints the calling connection sent that this server still holds, and those it finished.</summary>
    /// <param name="serverId">The ID of the server that asks, which the signature stands in for.</param>
    /// <returns>The rows still held and the hints finished recently.</returns>
    [HttpGet("Status")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<QueueStatusResponse> Status([FromQuery] string? serverId)
    {
        var (peer, refusal) = Sender(serverId);
        if (peer is null)
        {
            return refusal!;
        }

        // The signature says who asks, so only that connection's hints are read.
        var prefix = peer.PeerId + ":";
        var completed = _inboundWorker.RecentlyCompleted
            .Where(c => c.HintId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return Ok(new QueueStatusResponse
        {
            ServerId = _identity.ServerId(),
            Inbound = _inbound.GetForOrigin(peer.PeerId).Select(InboundHintDto.From).ToList(),
            CompletedHints = completed
        });
    }

    /// <summary>Says what this server reads from the sender, so the sender announces only what is wanted.</summary>
    /// <param name="serverId">The ID of the server that asks, which the signature stands in for.</param>
    /// <returns>What this server wants announced.</returns>
    [HttpGet("Interest")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public ActionResult<PeerInterest> Interest([FromQuery] string? serverId)
    {
        var (peer, refusal) = Sender(serverId);
        if (peer is null)
        {
            return refusal!;
        }

        return Ok(peer.Pulls ? PeerInterest.For(_configManager.Configuration, peer) : new PeerInterest { Revision = "none" });
    }

    /// <summary>Finds the local item that matches a path, a name, or provider ids.</summary>
    /// <param name="request">The path, name, or provider IDs to match on.</param>
    /// <param name="userManager">Finds the connection's Plays as user.</param>
    /// <param name="libraryManager">Finds the matched item, to check that user may see it.</param>
    /// <returns>The matching item, when there is one.</returns>
    [HttpPost("Lookup")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<PeerLookupResponse> Lookup([FromBody] PeerLookupRequest request, [FromServices] MediaBrowser.Controller.Library.IUserManager userManager, [FromServices] MediaBrowser.Controller.Library.ILibraryManager libraryManager)
    {
        if (request is null || (string.IsNullOrWhiteSpace(request.Path) && string.IsNullOrWhiteSpace(request.Name) && request.ProviderIds is not { Count: > 0 } && request.SeriesProviderIds is not { Count: > 0 }))
        {
            return BadRequest("A request body with a Path, a Name, or provider ids is required.");
        }

        if (request.Path?.Length > 4096 || request.Name?.Length > 512 || request.ItemType?.Length > 128
            || request.ProviderIds?.Count > PeerItemLookup.MaxProviderIds || request.SeriesProviderIds?.Count > PeerItemLookup.MaxProviderIds)
        {
            return BadRequest("The Path, Name, or ItemType is too long.");
        }

        var found = _lookup.Find(request);
        if (found.Found
            && ZooidCaller.PlaysAs(HttpContext) is { } scoped
            && (userManager.GetUserById(scoped) is not { } user
                || !Guid.TryParse(found.ItemId, out var itemId)
                || libraryManager.GetItemById(itemId) is not { } item
                || !item.IsVisible(user)))
        {
            return Ok(new PeerLookupResponse());
        }

        return Ok(found);
    }

    /// <summary>Reads the media segments of a batch of this server's items, leaving out the ones Zooid copied here.</summary>
    /// <param name="request">The items whose segments are read.</param>
    /// <param name="reader">Reads each item's segments.</param>
    /// <returns>One entry for each item, in order.</returns>
    [HttpPost("Segments")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PeerSegmentsResponse>> Segments([FromBody] PeerSegmentsRequest request, [FromServices] Services.Peer.PeerSegmentReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (request?.ItemIds is not { Count: > 0 } ids)
        {
            return BadRequest("A request body with ItemIds is required.");
        }

        if (ids.Count > PeerSegmentsRequest.MaxItems || ids.Any(id => id is null || id.Length > 64))
        {
            return BadRequest($"At most {PeerSegmentsRequest.MaxItems} ItemIds, each an item id, are allowed.");
        }

        return Ok(await reader.ReadAsync(ids, ZooidCaller.PlaysAs(HttpContext)).ConfigureAwait(false));
    }

    /// <summary>Returns the stamps this server holds for a batch of its own keys, leaving out keys with none.</summary>
    /// <param name="request">The kind and the keys to read.</param>
    /// <returns>The stamp of each key that has one.</returns>
    [HttpPost("Versions")]
    [RequireCompatibleProtocol]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<VersionsResponse> Versions([FromBody] VersionsRequest request)
    {
        if (request is null || request.Keys is null)
        {
            return BadRequest("A request body with Keys is required.");
        }

        if (request.Keys.Count > HintProtocol.MaxHintsPerRequest || request.Keys.Any(k => k is null))
        {
            return BadRequest($"At most {HintProtocol.MaxHintsPerRequest} keys per request, none of them null.");
        }

        return Ok(new VersionsResponse { Items = _versions.GetMany(request.Kind, request.Keys).ToList() });
    }
}
