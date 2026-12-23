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
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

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
    private readonly DisconnectService _disconnects;
    private readonly AddressLock _lock;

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
    /// <param name="disconnects">Ends a connection on both servers.</param>
    /// <param name="addressLock">Knows where each connection last called from.</param>
    public ConnectionsController(IdentityStore identity, ConnectStore store, ConnectionBook book, JoinService joins, IntroductionService introductions, IPluginConfigurationManager config, PairKeyCache keys, TimeProvider time, DisconnectService disconnects, AddressLock addressLock)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(joins);
        ArgumentNullException.ThrowIfNull(introductions);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(disconnects);
        ArgumentNullException.ThrowIfNull(addressLock);
        _disconnects = disconnects;
        _lock = addressLock;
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
        overview.Connections.AddRange(config.Servers.Where(s => s.Identity?.Accepted == true).Select(s => (s, _lock.LastCallerOf(s.PeerId))).Select(t => new ConnectionRow(
            t.s.PeerId, ServerIds.Fingerprint(t.s.PeerId), t.s.DisplayName, t.s.Identity!.Role.ToString(), t.s.Url, t.s.Mode.ToString(), t.s.IsEnabled, _book.IsManager(t.s.PeerId), t.s.ManagedHere,
            t.Item2?.Address ?? string.Empty, t.Item2?.CalledUnix ?? 0, t.Item2?.Refused ?? false)));
        overview.Pending.AddRange(state.Pending.Select(p => new PendingRow(
            p.Kind.ToString(), p.ServerId, ServerIds.WellFormed(p.ServerId) ? ServerIds.Fingerprint(p.ServerId) : string.Empty, p.Name,
            names.GetValueOrDefault(p.IntroducerId, string.Empty), p.IntroducerId, p.ArrivedUnix, p.Ignored)));
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        overview.Codes.AddRange(state.Codes.Where(c => c.ExpiresUnix > now).Select(c => new CodeRow(c.CodeId, c.ExpiresUnix, c.AcceptOnUse, c.UsedBy.Length > 0)));
        overview.Outgoing.AddRange(state.Outgoing.Select(o => (o, JoinCode.Decode(o.Code))).Where(t => t.Item2 is not null).Select(t => new OutgoingRow(
            t.Item2!.ServerId, ServerIds.Fingerprint(t.Item2.ServerId), t.Item2.Url, ReasonText.Read(t.o.LastAnswer, Language), t.o.LastAskedUnix, t.Item2.ExpiresUnix)));
        return Ok(overview);
    }

    /// <summary>
    /// Lists every row of the Connections table: the connections in rank order, then what waits here, the joins this server
    /// started, and the blocked servers, one page at a time.
    /// </summary>
    /// <param name="skip">How many rows to pass over.</param>
    /// <param name="take">The most rows to answer, clamped to 200.</param>
    /// <param name="search">Narrows the rows to those whose name, address, or fingerprint holds it, when given.</param>
    /// <param name="filter">Narrows the rows to Connected, Off, Waiting, Joining, or Blocked, when given.</param>
    /// <returns>A page of rows with the total count.</returns>
    [HttpGet("Rows")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<PagedResult<ConnectionListRow>> Rows([FromQuery] int skip = 0, [FromQuery] int take = 50, [FromQuery] string? search = null, [FromQuery] string? filter = null)
    {
        var page = new PagedQuery { Skip = skip, Take = take }.Clamp();
        (skip, take) = (page.Skip, page.Take);
        var rows = AllRows();
        if (!string.IsNullOrWhiteSpace(filter) && !string.Equals(filter, "all", StringComparison.OrdinalIgnoreCase))
        {
            // Waiting also holds what the admin hid, which reads Ignored.
            rows = rows.Where(r => string.Equals(r.State, filter, StringComparison.OrdinalIgnoreCase)
                || (string.Equals(filter, "Waiting", StringComparison.OrdinalIgnoreCase) && r.State == "Ignored")).ToList();
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var text = search.Trim();
            rows = rows.Where(r => r.Name.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Url.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Fingerprint.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return Ok(new PagedResult<ConnectionListRow>(rows.Skip(skip).Take(take).ToList(), rows.Count, skip, take));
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
            return Ok(Said(200, _joins.MakeCode(request.Url, request.AcceptOnUse).Encode()));
        }
        catch (InvalidOperationException ex)
        {
            return Ok(Said(400, ReasonText.Of(ex)));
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
        var message = outcome.Status == 200 ? ReasonText.Of(TranslationKeys.ConnectConnectedTo, outcome.Answer!.Name) : outcome.Reason ?? string.Empty;
        return Ok(Said(outcome.Status, message));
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

        var message = outcome.Status == 200 ? ReasonText.Of(TranslationKeys.ConnectConnectedTo, outcome.Answer!.Name) : outcome.Reason ?? string.Empty;
        return Ok(Said(outcome.Status, message));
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
                    var state = _store.Load();
                    var pending = state.Pending.FirstOrDefault(p => p.Kind == PendingKind.Join && p.ServerId == serverId)
                        ?? throw new ReasonException(TranslationKeys.JoinNoneWaiting);

                    // The joiner finishes with its code, so a join whose code ran out could never finish on its side.
                    var code = state.Codes.FirstOrDefault(c => c.CodeId == pending.CodeId);
                    if (code is null || code.ExpiresUnix <= _time.GetUtcNow().ToUnixTimeSeconds())
                    {
                        _store.Update(s => s.Pending.RemoveAll(p => p.Kind == PendingKind.Join && p.ServerId == serverId));
                        throw new ReasonException(TranslationKeys.JoinCodeGone);
                    }

                    _book.Accept(new PublicIdentity(pending.ServerId, pending.SigningPublicKey, pending.ExchangePublicKey, pending.InstallMarker), pending.Name, pending.Role, pending.Urls, pending.AllowPrivateNetwork);
                    _store.Update(s => s.Pending.RemoveAll(p => p.Kind == PendingKind.Join && p.ServerId == serverId));
                    return Ok(Said(200, ReasonText.Of(TranslationKeys.JoinAccepted)));
                case PendingKind.IntroduceAsk:
                    await _introductions.AgreeAsync(serverId, introducerId ?? string.Empty, cancellationToken).ConfigureAwait(false);
                    return Ok(Said(200, ReasonText.Of(TranslationKeys.IntroduceAgreed)));
                default:
                    var connected = await _introductions.AcceptIntroductionAsync(serverId, cancellationToken).ConfigureAwait(false);
                    return Ok(Said(connected ? 200 : 502, connected ? ReasonText.Of(TranslationKeys.ConnectConnected) : ReasonText.Of(TranslationKeys.IntroduceNoAnswer)));
            }
        }
        catch (InvalidOperationException ex)
        {
            return Ok(Said(400, ReasonText.Of(ex)));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException || ex.IsUnreachable(cancellationToken))
        {
            return Ok(Said(502, ReasonText.Of(TranslationKeys.ErrorUnreachableTryLater)));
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
            return Ok(Said(200, await _introductions.IntroduceAsync(request.ServerId, request.ToServerId, cancellationToken).ConfigureAwait(false)));
        }
        catch (InvalidOperationException ex)
        {
            return Ok(Said(400, ReasonText.Of(ex)));
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException || ex.IsUnreachable(cancellationToken))
        {
            return Ok(Said(502, ReasonText.Of(TranslationKeys.ErrorUnreachableTryLater)));
        }
    }

    /// <summary>
    /// Tells the other server, then disconnects it and removes its rows, hints, and links. Copies and pool files stay.
    /// A request the page drops still ends the connection here.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>204, or 404 when there is no such connection.</returns>
    [HttpPost("{serverId}/Disconnect")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Disconnect(string serverId)
        => await _disconnects.DisconnectAsync(serverId).ConfigureAwait(false) ? NoContent() : NotFound();

    /// <summary>
    /// Blocks or unblocks a server ID. Blocking saves the block first, then disconnects it on both servers.
    /// </summary>
    /// <param name="serverId">The server ID.</param>
    /// <param name="blocked">Whether to block or unblock it.</param>
    /// <returns>204, or 400 for a malformed ID.</returns>
    [HttpPost("{serverId}/Block")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> Block(string serverId, [FromQuery] bool blocked = true)
    {
        if (!ServerIds.WellFormed(serverId))
        {
            return BadRequest();
        }

        lock (ConfigurationSaveLock.Sync)
        {
            // Every signed request reads the list, so a new one takes its place and the old one is never changed under a reader.
            var list = _config.Configuration.BlockedServerIds.Where(id => id != serverId).ToList();
            if (blocked)
            {
                list.Add(serverId);
            }

            _config.Configuration.BlockedServerIds = list;
            _config.SaveConfiguration();
        }

        if (blocked)
        {
            _store.Update(s => s.Pending.RemoveAll(p => p.ServerId == serverId));
            await _disconnects.DisconnectAsync(serverId).ConfigureAwait(false);
        }

        return NoContent();
    }

    /// <summary>Gets the language of the page that asked.</summary>
    private string Language => HttpContext is null ? StolonTranslations.FallbackLanguage : StolonTranslations.RequestLanguage(Request);

    /// <summary>
    /// Builds an answer for the page, with kept text read in the page's language.
    /// </summary>
    /// <param name="status">The outcome's status.</param>
    /// <param name="text">The message, as kept text or plain words.</param>
    /// <returns>The answer.</returns>
    private ConnectResult Said(int status, string? text) => new(status, ReasonText.Read(text, Language) ?? string.Empty);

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
        return Ok(Said(200, ServerIds.Fingerprint(PublicIdentity.Of(made).ServerId)));
    }

    private List<ConnectionListRow> AllRows()
    {
        var config = _config.Configuration;
        var state = _store.Load();
        var names = config.Servers.Where(s => s.PeerId.Length > 0).ToDictionary(s => s.PeerId, s => s.DisplayName, StringComparer.Ordinal);
        static string Print(string id) => ServerIds.WellFormed(id) ? ServerIds.Fingerprint(id) : string.Empty;
        var rows = new List<ConnectionListRow>();
        var rank = 0;
        foreach (var s in config.Servers.Where(s => s.Identity?.Accepted == true))
        {
            rank++;
            rows.Add(new ConnectionListRow
            {
                Id = "connection:" + s.PeerId,
                State = s.IsEnabled ? "Connected" : "Off",
                ServerId = s.PeerId,
                Fingerprint = Print(s.PeerId),
                Name = s.DisplayName,
                Role = s.Identity!.Role.ToString(),
                Url = s.Url,
                Direction = s.Mode.ToString(),
                Rank = rank,
                IsManager = _book.IsManager(s.PeerId),
                ManagedHere = s.ManagedHere,
            });
        }

        rows.AddRange(state.Pending.OrderByDescending(p => p.ArrivedUnix).Select(p => new ConnectionListRow
        {
            Id = "waiting:" + p.Kind + ":" + p.ServerId + ":" + p.IntroducerId,
            State = p.Ignored ? "Ignored" : "Waiting",
            ServerId = p.ServerId,
            Fingerprint = Print(p.ServerId),
            Name = p.Name,
            Role = p.Role.ToString(),
            Url = p.Urls.FirstOrDefault() ?? string.Empty,
            PendingKind = p.Kind.ToString(),
            IntroducerName = names.GetValueOrDefault(p.IntroducerId, string.Empty),
            IntroducerId = p.IntroducerId,
            AtUnix = p.ArrivedUnix,
        }));

        foreach (var (join, code) in state.Outgoing.Select(o => (o, JoinCode.Decode(o.Code))))
        {
            if (code is null)
            {
                continue;
            }

            rows.Add(new ConnectionListRow
            {
                Id = "joining:" + code.ServerId,
                State = "Joining",
                ServerId = code.ServerId,
                Fingerprint = Print(code.ServerId),
                Name = code.Url,
                Url = code.Url,
                LastAnswer = ReasonText.Read(join.LastAnswer, Language),
                AtUnix = join.LastAskedUnix,
                ExpiresUnix = code.ExpiresUnix,
            });
        }

        rows.AddRange(config.BlockedServerIds.Select(id => new ConnectionListRow
        {
            Id = "blocked:" + id,
            State = "Blocked",
            ServerId = id,
            Fingerprint = Print(id),
            Name = Print(id),
        }));
        return rows;
    }
}
