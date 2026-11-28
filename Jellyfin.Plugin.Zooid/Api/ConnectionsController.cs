using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Mime;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// The Connections page's actions: join codes, joining, answering what waits, introducing, cutting, and blocking.
/// </summary>
[ApiController]
[Authorize(Policy = "RequiresElevation")]
[Route("Zooid/Connections")]
[Produces(MediaTypeNames.Application.Json)]
public class ConnectionsController : ControllerBase
{
    private readonly IdentityStore _identity;
    private readonly ConnectStore _store;
    private readonly ConnectionBook _book;
    private readonly JoinService _joins;
    private readonly IntroductionService _introductions;
    private readonly IPluginConfigurationManager _config;
    private readonly PairKeyCache _keys;
    private readonly TimeProvider _time;
    private readonly ConnectionRows _rows;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionsController"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="store">What is still being connected.</param>
    /// <param name="book">The connections.</param>
    /// <param name="joins">Makes codes and joins.</param>
    /// <param name="introductions">Runs introductions.</param>
    /// <param name="config">Reads and saves the block list.</param>
    /// <param name="keys">Forgets keys after a new identity.</param>
    /// <param name="time">The clock that decides which codes have expired.</param>
    public ConnectionsController(IdentityStore identity, ConnectStore store, ConnectionBook book, JoinService joins, IntroductionService introductions, IPluginConfigurationManager config, PairKeyCache keys, TimeProvider time, ConnectionRows rows)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(joins);
        ArgumentNullException.ThrowIfNull(introductions);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(rows);
        _rows = rows;
        _identity = identity;
        _store = store;
        _book = book;
        _joins = joins;
        _introductions = introductions;
        _config = config;
        _keys = keys;
        _time = time;
    }

    /// <summary>
    /// Gets this server's identity, connections, and everything waiting.
    /// </summary>
    /// <returns>The overview.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ConnectionsOverview> Get()
    {
        var config = _config.Configuration;
        var state = _store.Load();
        var me = _identity.ServerId();
        var names = config.Servers.Where(s => s.PeerId.Length > 0).ToDictionary(s => s.PeerId, s => s.DisplayName, StringComparer.Ordinal);
        var overview = new ConnectionsOverview { ServerId = me, Fingerprint = ServerIds.Fingerprint(me), Blocked = config.BlockedServerIds.ToList() };
        overview.Connections.AddRange(config.Servers.Where(s => s.Identity?.Accepted == true).Select(s => new ConnectionRow(
            s.PeerId, ServerIds.Fingerprint(s.PeerId), s.DisplayName, s.Identity!.Role.ToString(), s.Url, s.Mode.ToString(), s.IsEnabled, _book.IsManager(s.PeerId))));
        overview.Pending.AddRange(state.Pending.Select(p => new PendingRow(
            p.Kind.ToString(), p.ServerId, ServerIds.WellFormed(p.ServerId) ? ServerIds.Fingerprint(p.ServerId) : string.Empty, p.Name,
            names.GetValueOrDefault(p.IntroducerId, string.Empty), p.IntroducerId, p.ArrivedUnix, p.Ignored)));
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        overview.Codes.AddRange(state.Codes.Where(c => c.ExpiresUnix > now).Select(c => new CodeRow(c.CodeId, c.ExpiresUnix, c.AcceptOnUse, c.UsedBy.Length > 0)));
        overview.Outgoing.AddRange(state.Outgoing.Select(o => (o, JoinCode.Decode(o.Code))).Where(t => t.Item2 is not null).Select(t => new OutgoingRow(
            t.Item2!.ServerId, ServerIds.Fingerprint(t.Item2.ServerId), t.Item2.Url, t.o.LastAnswer, t.o.LastAskedUnix, t.Item2.ExpiresUnix)));
        return Ok(overview);
    }

    /// <summary>
    /// Makes a join code for another server to use.
    /// </summary>
    /// <param name="request">The address and whether use connects at once.</param>
    /// <returns>The code to hand over, or a 400 outcome with the reason when this server has no address yet.</returns>
    [HttpPost("Codes")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ConnectResult> MakeCode([FromBody] NewCodeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return Ok(new ConnectResult(200, _joins.MakeCode(request.Url, request.AcceptOnUse).Encode()));
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new ConnectResult(400, ex.Message));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            return Ok(new ConnectResult(502, "That server could not be reached. Try again later."));
        }
    }

    /// <summary>
    /// Withdraws an open join code.
    /// </summary>
    /// <param name="codeId">The code's ID.</param>
    /// <returns>204.</returns>
    [HttpDelete("Codes/{codeId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult DropCode(string codeId)
    {
        _store.Update(s => s.Codes.RemoveAll(c => c.CodeId == codeId));
        return NoContent();
    }

    /// <summary>
    /// Joins another server with its code, or asks again for a join that waits.
    /// </summary>
    /// <param name="request">The code and whether its address may be private.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome.</returns>
    [HttpPost("Join")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ConnectResult>> Join([FromBody] UseCodeRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = await _joins.JoinAsync(request.Code, request.AllowPrivateNetwork, cancellationToken).ConfigureAwait(false);
        var message = outcome.Status == 200 ? "Connected to " + outcome.Answer!.Name + "." : outcome.Reason ?? string.Empty;
        return Ok(new ConnectResult(outcome.Status, message));
    }

    /// <summary>
    /// Tries again a join this server started that waits on the other server.
    /// </summary>
    /// <param name="serverId">The ID of the server whose code it used.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome, or 404 when no join waits on that server.</returns>
    [HttpPost("Outgoing/{serverId}/Retry")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ConnectResult>> RetryOutgoing(string serverId, CancellationToken cancellationToken)
    {
        var outcome = await _joins.RetryOutgoingAsync(serverId, cancellationToken).ConfigureAwait(false);
        if (outcome is null)
        {
            return NotFound();
        }

        var message = outcome.Status == 200 ? "Connected to " + outcome.Answer!.Name + "." : outcome.Reason ?? string.Empty;
        return Ok(new ConnectResult(outcome.Status, message));
    }

    /// <summary>
    /// Stops a join this server started that waits on the other server.
    /// </summary>
    /// <param name="serverId">The ID of the server whose code it used.</param>
    /// <returns>204, or 404 when no join waits on that server.</returns>
    [HttpDelete("Outgoing/{serverId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult WithdrawOutgoing(string serverId) => _joins.WithdrawOutgoing(serverId) ? NoContent() : NotFound();

    /// <summary>
    /// Accepts a join or introduction waiting on this server.
    /// </summary>
    /// <param name="kind">Join, IntroduceAsk, or Introduction.</param>
    /// <param name="serverId">The other server's ID.</param>
    /// <param name="introducerId">For an ask, the server that asked.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>The outcome.</returns>
    [HttpPost("Pending/{kind}/{serverId}/Accept")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ConnectResult>> Accept(PendingKind kind, string serverId, [FromQuery] string? introducerId, CancellationToken cancellationToken)
    {
        try
        {
            switch (kind)
            {
                case PendingKind.Join:
                    var pending = _store.Load().Pending.FirstOrDefault(p => p.Kind == PendingKind.Join && p.ServerId == serverId)
                        ?? throw new InvalidOperationException("No join from that server is waiting.");
                    _book.Accept(new PublicIdentity(pending.ServerId, pending.SigningPublicKey, pending.ExchangePublicKey, pending.InstallMarker), pending.Name, pending.Role, pending.Urls, pending.AllowPrivateNetwork);
                    _store.Update(s => s.Pending.RemoveAll(p => p.Kind == PendingKind.Join && p.ServerId == serverId));
                    return Ok(new ConnectResult(200, "Accepted. The join finishes the next time that server asks."));
                case PendingKind.IntroduceAsk:
                    await _introductions.AgreeAsync(serverId, introducerId ?? string.Empty, cancellationToken).ConfigureAwait(false);
                    return Ok(new ConnectResult(200, "Agreed. The introduction goes on."));
                default:
                    var connected = await _introductions.AcceptIntroductionAsync(serverId, cancellationToken).ConfigureAwait(false);
                    return Ok(new ConnectResult(connected ? 200 : 502, connected ? "Connected." : "The introduced server did not answer. Try again later."));
            }
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new ConnectResult(400, ex.Message));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            return Ok(new ConnectResult(502, "That server could not be reached. Try again later."));
        }
    }

    /// <summary>
    /// Rejects a join or introduction waiting on this server.
    /// </summary>
    /// <param name="kind">Join, IntroduceAsk, or Introduction.</param>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>204.</returns>
    [HttpPost("Pending/{kind}/{serverId}/Reject")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Reject(PendingKind kind, string serverId)
    {
        _store.Update(s => s.Pending.RemoveAll(p => p.Kind == kind && p.ServerId == serverId));
        return NoContent();
    }

    /// <summary>
    /// Hides a join or introduction. It can still be accepted later.
    /// </summary>
    /// <param name="kind">Join, IntroduceAsk, or Introduction.</param>
    /// <param name="serverId">The other server's ID.</param>
    /// <param name="ignored">Whether to hide or show it.</param>
    /// <returns>204.</returns>
    [HttpPost("Pending/{kind}/{serverId}/Ignore")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult Ignore(PendingKind kind, string serverId, [FromQuery] bool ignored = true)
    {
        _store.Update(s =>
        {
            foreach (var p in s.Pending.Where(p => p.Kind == kind && p.ServerId == serverId))
            {
                p.Ignored = ignored;
            }
        });
        return NoContent();
    }

    /// <summary>
    /// Introduces one connection to another.
    /// </summary>
    /// <param name="request">The two connections.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>The outcome.</returns>
    [HttpPost("Introduce")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<ConnectResult>> Introduce([FromBody] IntroduceRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        try
        {
            return Ok(new ConnectResult(200, await _introductions.IntroduceAsync(request.ServerId, request.ToServerId, cancellationToken).ConfigureAwait(false)));
        }
        catch (InvalidOperationException ex)
        {
            return Ok(new ConnectResult(400, ex.Message));
        }
        catch (Exception ex) when (ex is HttpRequestException or System.Text.Json.JsonException)
        {
            return Ok(new ConnectResult(502, "That server could not be reached. Try again later."));
        }
    }

    /// <summary>
    /// Cuts a connection and removes its rows, hints, and links. Copies and pool files stay.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>204, or 404 when there is no such connection.</returns>
    [HttpPost("{serverId}/Cut")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult Cut(string serverId) => CutAndForget(serverId) ? NoContent() : NotFound();

    /// <summary>
    /// Blocks or unblocks a server ID. Blocking also cuts the connection.
    /// </summary>
    /// <param name="serverId">The server ID.</param>
    /// <param name="blocked">Whether to block or unblock it.</param>
    /// <returns>204, or 400 for a malformed ID.</returns>
    [HttpPost("{serverId}/Block")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult Block(string serverId, [FromQuery] bool blocked = true)
    {
        if (!ServerIds.WellFormed(serverId))
        {
            return BadRequest();
        }

        lock (ConfigurationSaveLock.Sync)
        {
            var list = _config.Configuration.BlockedServerIds;
            list.RemoveAll(id => id == serverId);
            if (blocked)
            {
                list.Add(serverId);
            }

            _config.SaveConfiguration();
        }

        if (blocked)
        {
            CutAndForget(serverId);
            _store.Update(s => s.Pending.RemoveAll(p => p.ServerId == serverId));
        }

        return NoContent();
    }

    /// <summary>
    /// Makes a new identity for this server. Every connection must accept it again by hand.
    /// </summary>
    /// <returns>The new fingerprint.</returns>
    [HttpPost("Identity/Renew")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<ConnectResult> Renew()
    {
        var made = _identity.Renew();
        _keys.Clear();
        return Ok(new ConnectResult(200, ServerIds.Fingerprint(PublicIdentity.Of(made).ServerId)));
    }

    private bool CutAndForget(string serverId)
    {
        var gone = _book.Cut(serverId);
        if (gone is null)
        {
            return false;
        }

        _rows.Forget(gone.Key, serverId);
        return true;
    }
}
