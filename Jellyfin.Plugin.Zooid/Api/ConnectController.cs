using System;
using System.Net.Http;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The routes other servers call to connect: joins and the last step of an introduction, which come before the two share a key,
/// the signed steps of an introduction between connections, and a connection's word that it ended the connection.
/// </summary>
[ApiController]
[Route("Zooid/Connect")]
[Produces(MediaTypeNames.Application.Json)]
public class ConnectController : ControllerBase
{
    private readonly JoinService _joins;
    private readonly IntroductionService _introductions;
    private readonly JoinRateLimiter _limiter;
    private readonly DisconnectService _disconnects;
    private readonly ILogger<ConnectController> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectController"/> class.
    /// </summary>
    /// <param name="joins">Answers joins.</param>
    /// <param name="introductions">Runs introductions.</param>
    /// <param name="limiter">Limits calls before a key is shared.</param>
    /// <param name="disconnects">Ends a connection the other server ended.</param>
    /// <param name="logger">Writes refusals.</param>
    public ConnectController(JoinService joins, IntroductionService introductions, JoinRateLimiter limiter, DisconnectService disconnects, ILogger<ConnectController> logger)
    {
        ArgumentNullException.ThrowIfNull(joins);
        ArgumentNullException.ThrowIfNull(introductions);
        ArgumentNullException.ThrowIfNull(limiter);
        ArgumentNullException.ThrowIfNull(disconnects);
        ArgumentNullException.ThrowIfNull(logger);
        _joins = joins;
        _introductions = introductions;
        _limiter = limiter;
        _disconnects = disconnects;
        _logger = logger;
    }

    /// <summary>
    /// Answers a server that uses one of this server's join codes.
    /// </summary>
    /// <param name="request">The join request.</param>
    /// <returns>200 with this server's identity, 202 while the admin decides, 403 when refused, or 429 when called too often.</returns>
    [HttpPost("Join")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult<JoinAnswer> Join([FromBody] JoinRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_limiter.TryCall(HttpContext.Connection.RemoteIpAddress))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }

        var outcome = _joins.Answer(request, PrivateCaller());
        if (outcome.Status == 200)
        {
            return Ok(outcome.Answer);
        }

        if (outcome.Status == 202)
        {
            return Accepted();
        }

        _logger.LogInformation("Refused a join from {ServerId}: {Reason}", FormatUtilities.SanitizeForLog(request.ServerId), ReasonText.English(outcome.Reason));
        return StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <summary>
    /// Answers the last step of an introduction: a server joins this one with a ticket this one issued.
    /// </summary>
    /// <param name="join">The join.</param>
    /// <returns>200 when connected, 403 when refused, or 429 when called too often.</returns>
    [HttpPost("TicketJoin")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public ActionResult TicketJoin([FromBody] TicketJoin join)
    {
        ArgumentNullException.ThrowIfNull(join);
        if (!_limiter.TryCall(HttpContext.Connection.RemoteIpAddress))
        {
            return StatusCode(StatusCodes.Status429TooManyRequests);
        }

        return _introductions.AnswerTicketJoin(join, PrivateCaller()) ? Ok() : StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <summary>
    /// Asks this server, from a connection, to agree to meet another of that connection's connections.
    /// </summary>
    /// <param name="ask">The ask.</param>
    /// <returns>200 with a signed ticket when agreed at once, or 202 while the admin decides.</returns>
    [HttpPost("IntroduceAsk")]
    [AllowAnonymous]
    [ZooidSigned]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public ActionResult<IntroductionMessage> IntroduceAsk([FromBody] IntroduceAsk ask)
    {
        var from = ZooidSignedFilter.ConnectionOf(HttpContext)!;
        var message = _introductions.AnswerAsk(from.ServerId, ask);
        return message is null ? Accepted() : Ok(message);
    }

    /// <summary>
    /// Takes, from a connection this server asked, its signed ticket, and carries it on.
    /// </summary>
    /// <param name="message">The ticket and the signer's details.</param>
    /// <param name="cancellationToken">Cancels the carry.</param>
    /// <returns>200 when carried, 403 when the ticket does not fit or the server it names refused it, or 502 when that server cannot be reached.</returns>
    [HttpPost("Ticket")]
    [AllowAnonymous]
    [ZooidSigned]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status502BadGateway)]
    public async Task<ActionResult> Ticket([FromBody] IntroductionMessage message, CancellationToken cancellationToken)
    {
        var from = ZooidSignedFilter.ConnectionOf(HttpContext)!;
        try
        {
            return await _introductions.CarryAsync(from.ServerId, message, cancellationToken).ConfigureAwait(false)
                ? Ok()
                : StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogInformation("Did not carry a ticket from {ServerId}: {Reason}", from.ServerId, ex.Message);
            return StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (Exception ex) when (ex.IsUnreachable(cancellationToken))
        {
            _logger.LogInformation("Could not carry a ticket from {ServerId}: {Reason}", from.ServerId, ex.Message);
            return StatusCode(StatusCodes.Status502BadGateway);
        }
    }

    /// <summary>
    /// Takes an introduction a connection carried to this server.
    /// </summary>
    /// <param name="message">The introduction.</param>
    /// <param name="cancellationToken">Cancels the join when it is accepted at once.</param>
    /// <returns>200 when kept, or 403 when the ticket does not fit.</returns>
    [HttpPost("Introduce")]
    [AllowAnonymous]
    [ZooidSigned]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> Introduce([FromBody] IntroductionMessage message, CancellationToken cancellationToken)
    {
        var from = ZooidSignedFilter.ConnectionOf(HttpContext)!;
        return await _introductions.ReceiveAsync(from.ServerId, message, cancellationToken).ConfigureAwait(false)
            ? Ok()
            : StatusCode(StatusCodes.Status403Forbidden);
    }

    /// <summary>
    /// Ends the connection with the caller, which ended it on its side. This server does not call it back.
    /// A caller turned off here or outside its address lock is still taken, since this only removes the caller.
    /// </summary>
    /// <returns>204 when disconnected, or 404 when the caller is not a connection here.</returns>
    [HttpPost("Disconnect")]
    [AllowAnonymous]
    [ZooidSigned]
    [ZooidEndsConnection]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Disconnect()
    {
        var from = ZooidSignedFilter.ConnectionOf(HttpContext)!;
        return _disconnects.Disconnected(from.ServerId) ? NoContent() : NotFound();
    }

    // A caller on a private network may be called back at its private addresses, and one on the internet may not.
    private bool PrivateCaller()
    {
        var address = HttpContext.Connection.RemoteIpAddress;
        if (address is null)
        {
            return false;
        }

        address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        return System.Net.IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal || IsPrivateV4(address);
    }

    private static bool IsPrivateV4(System.Net.IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 100 && b[1] >= 64 && b[1] <= 127) || (b[0] == 169 && b[1] == 254);
    }
}
