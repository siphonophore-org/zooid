using System;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Introduces two connections to each other. Both must agree: the introduced server signs a ticket naming the other,
/// the introducer carries it, and the other joins with it.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class IntroductionService
{
    /// <summary>The route that asks a server to agree to meet another.</summary>
    public const string AskPath = "/Zooid/Connect/IntroduceAsk";

    /// <summary>The route a server sends its signed ticket back to the introducer on.</summary>
    public const string TicketPath = "/Zooid/Connect/Ticket";

    /// <summary>The route the introducer carries the ticket to the other server on.</summary>
    public const string IntroducePath = "/Zooid/Connect/Introduce";

    /// <summary>The route the other server joins the introduced one on.</summary>
    public const string TicketJoinPath = "/Zooid/Connect/TicketJoin";

    private readonly IdentityStore _identity;
    private readonly ConnectStore _store;
    private readonly ConnectionBook _book;
    private readonly IPluginConfigurationManager _config;
    private readonly PeerCaller _peers;
    private readonly IJoinTransport _joins;
    private readonly TimeProvider _time;
    private readonly ILogger<IntroductionService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="IntroductionService"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="store">Introductions still being made.</param>
    /// <param name="book">The connections.</param>
    /// <param name="config">Reads this server's name, role, and addresses.</param>
    /// <param name="peers">Sends signed calls to connections.</param>
    /// <param name="joins">Sends the unsigned last step, before the two share a key.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public IntroductionService(IdentityStore identity, ConnectStore store, ConnectionBook book, IPluginConfigurationManager config, PeerCaller peers, IJoinTransport joins, TimeProvider time, ILogger<IntroductionService> logger)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(peers);
        ArgumentNullException.ThrowIfNull(joins);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _identity = identity;
        _store = store;
        _book = book;
        _config = config;
        _peers = peers;
        _joins = joins;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Starts an introduction from this server: asks one connection to agree to meet another.
    /// </summary>
    /// <param name="serverId">The connection to introduce.</param>
    /// <param name="toServerId">The connection to introduce it to.</param>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>A message for the admin.</returns>
    public async Task<string> IntroduceAsync(string serverId, string toServerId, CancellationToken cancellationToken)
    {
        var introduced = _book.Find(serverId) ?? throw new InvalidOperationException("That server is not connected.");
        var target = _book.Find(toServerId) ?? throw new InvalidOperationException("That server is not connected.");
        if (string.Equals(serverId, toServerId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Pick two different servers.");
        }

        using var response = await _peers.SendAsync(introduced, HttpMethod.Post, AskPath, new IntroduceAsk { ForServerId = toServerId, ForName = target.DisplayName }, cancellationToken).ConfigureAwait(false);
        if ((int)response.StatusCode == 202)
        {
            return introduced.DisplayName + " will be asked first.";
        }

        if (!response.IsSuccessStatusCode)
        {
            return introduced.DisplayName + " refused the introduction.";
        }

        var message = await response.Content.ReadFromJsonAsync<IntroductionMessage>(cancellationToken).ConfigureAwait(false);
        return await CarryAsync(serverId, message, cancellationToken).ConfigureAwait(false)
            ? "Introduced " + introduced.DisplayName + " to " + target.DisplayName + "."
            : target.DisplayName + " refused the introduction.";
    }

    /// <summary>
    /// Answers a connection that asks this server to agree to meet another. A manager's ask is agreed at once.
    /// </summary>
    /// <param name="introducerId">The connection that asks.</param>
    /// <param name="ask">The ask.</param>
    /// <returns>The signed ticket when agreed at once, or null when the admin decides.</returns>
    public IntroductionMessage? AnswerAsk(string introducerId, IntroduceAsk ask)
    {
        ArgumentNullException.ThrowIfNull(ask);
        if (!ServerIds.WellFormed(ask.ForServerId) || _book.Find(ask.ForServerId)?.Identity?.Accepted == true)
        {
            return null;
        }

        if (_book.IsManager(introducerId))
        {
            return Ticket(ask.ForServerId, introducerId);
        }

        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        _store.Update(s =>
        {
            s.Pending.RemoveAll(p => p.Kind == PendingKind.IntroduceAsk && p.ForServerId == ask.ForServerId && p.IntroducerId == introducerId);
            s.Pending.Add(new PendingConnection
            {
                Kind = PendingKind.IntroduceAsk,
                ServerId = ask.ForServerId,
                ForServerId = ask.ForServerId,
                Name = ask.ForName,
                IntroducerId = introducerId,
                ArrivedUnix = now,
            });
        });
        return null;
    }

    /// <summary>
    /// Agrees, as the admin, to an ask waiting on this server, and sends the ticket to the introducer.
    /// </summary>
    /// <param name="forServerId">The server this one agreed to meet.</param>
    /// <param name="introducerId">The server that asked.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>A task that ends when the ticket is sent.</returns>
    public async Task AgreeAsync(string forServerId, string introducerId, CancellationToken cancellationToken)
    {
        var introducer = _book.Find(introducerId) ?? throw new InvalidOperationException("The server that asked is no longer connected.");
        var message = Ticket(forServerId, introducerId);
        using var response = await _peers.SendAsync(introducer, HttpMethod.Post, TicketPath, message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        _store.Update(s => s.Pending.RemoveAll(p => p.Kind == PendingKind.IntroduceAsk && p.ForServerId == forServerId && p.IntroducerId == introducerId));
    }

    /// <summary>
    /// Carries a ticket a connection signed to the server it names, as the introducer.
    /// </summary>
    /// <param name="fromServerId">The connection that signed it.</param>
    /// <param name="message">The ticket and the signer's details.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns><c>true</c> when the server it names took it.</returns>
    /// <exception cref="InvalidOperationException">The ticket does not fit this introduction.</exception>
    public async Task<bool> CarryAsync(string fromServerId, IntroductionMessage? message, CancellationToken cancellationToken)
    {
        var ticket = message?.Ticket;
        var me = _identity.ServerId();
        if (ticket is null || !string.Equals(ticket.IssuerId, fromServerId, StringComparison.Ordinal) || !string.Equals(ticket.IntroducerId, me, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The ticket was not issued for this introduction.");
        }

        var target = _book.Find(ticket.ForServerId) ?? throw new InvalidOperationException("The server to introduce to is no longer connected.");
        if (!ticket.Check(ticket.ForServerId, _time.GetUtcNow()))
        {
            throw new InvalidOperationException("The ticket does not check out.");
        }

        using var response = await _peers.SendAsync(target, HttpMethod.Post, IntroducePath, message, cancellationToken).ConfigureAwait(false);
        return response.IsSuccessStatusCode;
    }

    /// <summary>
    /// Takes an introduction a connection carried to this server. A manager's introduction is accepted at once.
    /// </summary>
    /// <param name="introducerId">The connection that carried it.</param>
    /// <param name="message">The introduction.</param>
    /// <param name="cancellationToken">Cancels the join when accepted at once.</param>
    /// <returns><c>true</c> when it is good and kept or accepted.</returns>
    public async Task<bool> ReceiveAsync(string introducerId, IntroductionMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        var ticket = message.Ticket;
        var me = _identity.ServerId();
        if (ticket is null || !ticket.Check(me, _time.GetUtcNow()) || !string.Equals(ticket.IntroducerId, introducerId, StringComparison.Ordinal)
            || _config.Configuration.BlockedServerIds.Contains(ticket.IssuerId, StringComparer.Ordinal))
        {
            return false;
        }

        var pending = new PendingConnection
        {
            Kind = PendingKind.Introduction,
            ServerId = ticket.IssuerId,
            Name = message.Name,
            Role = message.Role,
            SigningPublicKey = ticket.SigningPublicKey,
            ExchangePublicKey = ticket.ExchangePublicKey,
            InstallMarker = ticket.InstallMarker,
            Urls = message.Urls.ToList(),
            IntroducerId = introducerId,
            Ticket = System.Text.Json.JsonSerializer.Serialize(ticket),
            ArrivedUnix = _time.GetUtcNow().ToUnixTimeSeconds(),
        };

        _store.Update(s =>
        {
            s.Pending.RemoveAll(p => p.Kind == PendingKind.Introduction && p.ServerId == pending.ServerId);
            s.Pending.Add(pending);
        });

        if (_book.IsManager(introducerId))
        {
            // The introduction is kept either way, so the admin can accept it again by hand if the join fails now.
            try
            {
                await AcceptIntroductionAsync(pending.ServerId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                _logger.LogWarning("Could not finish an introduction from the manager to {Name}: {Reason}", FormatUtilities.SanitizeForLog(pending.Name), ex.Message);
            }
        }

        return true;
    }

    /// <summary>
    /// Accepts, as the admin, an introduction waiting on this server: joins the introduced server with its own ticket.
    /// </summary>
    /// <param name="serverId">The introduced server.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns><c>true</c> when the two are connected.</returns>
    public async Task<bool> AcceptIntroductionAsync(string serverId, CancellationToken cancellationToken)
    {
        var pending = _store.Load().Pending.FirstOrDefault(p => p.Kind == PendingKind.Introduction && p.ServerId == serverId)
            ?? throw new InvalidOperationException("No introduction from that server is waiting.");
        var ticket = System.Text.Json.JsonSerializer.Deserialize<IntroductionTicket>(pending.Ticket)
            ?? throw new InvalidOperationException("The introduction's ticket cannot be read.");
        var identity = _identity.Get();
        var me = PublicIdentity.Of(identity);
        var config = _config.Configuration;
        if (config.OwnUrls.Count == 0)
        {
            throw new InvalidOperationException("Set this server's address under Settings first.");
        }

        var join = new TicketJoin
        {
            Ticket = ticket,
            ServerId = me.ServerId,
            SigningPublicKey = me.SigningPublicKey,
            ExchangePublicKey = me.ExchangePublicKey,
            InstallMarker = me.InstallMarker,
            Name = _config.LocalServerName,
            Role = config.Role,
            Urls = config.OwnUrls.ToList(),
            Signature = IdentityKeys.Sign(identity, Encoding.UTF8.GetBytes(TicketJoinText(ticket, me))),
        };

        var url = pending.Urls.FirstOrDefault() ?? throw new InvalidOperationException("The introduced server sent no address.");
        // An address from an introduction may be private only when the introducer's own entry allows private addresses.
        var privateOk = _book.Find(pending.IntroducerId)?.AllowPrivateNetwork ?? false;
        var sent = await _joins.SendTicketJoinAsync(url, privateOk, join, cancellationToken).ConfigureAwait(false);
        if (sent != 200)
        {
            _logger.LogWarning("{Name} did not take the introduction (status {Status})", FormatUtilities.SanitizeForLog(pending.Name), sent);
            return false;
        }

        _book.Accept(ticket.Issuer(), pending.Name, pending.Role, pending.Urls, privateOk);
        _store.Update(s => s.Pending.RemoveAll(p => p.Kind == PendingKind.Introduction && p.ServerId == serverId));
        return true;
    }

    /// <summary>
    /// Answers the last step of an introduction: a server joins this one with a ticket this one issued.
    /// </summary>
    /// <param name="join">The join.</param>
    /// <param name="fromPrivateAddress">Whether the request came from a private network address.</param>
    /// <returns><c>true</c> when the ticket is this server's own, unused, names the joiner, and the joiner proved its key.</returns>
    public bool AnswerTicketJoin(TicketJoin join, bool fromPrivateAddress)
    {
        ArgumentNullException.ThrowIfNull(join);
        var ticket = join.Ticket;
        var identity = _identity.Get();
        var me = PublicIdentity.Of(identity);
        var joiner = new PublicIdentity(join.ServerId, join.SigningPublicKey, join.ExchangePublicKey, join.InstallMarker);
        if (ticket is null || !joiner.IsGenuine
            || !string.Equals(ticket.IssuerId, me.ServerId, StringComparison.Ordinal)
            || !string.Equals(ticket.SigningPublicKey, me.SigningPublicKey, StringComparison.Ordinal)
            || !ticket.Check(joiner.ServerId, _time.GetUtcNow())
            || !IdentityKeys.Verify(joiner.SigningPublicKey, Encoding.UTF8.GetBytes(TicketJoinText(ticket, joiner)), join.Signature)
            || _config.Configuration.BlockedServerIds.Contains(joiner.ServerId, StringComparer.Ordinal))
        {
            return false;
        }

        // A ticket past its time is refused above, so its nonce need not be kept.
        var fresh = false;
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        _store.Update(s =>
        {
            foreach (var gone in s.UsedTickets.Where(t => t.Value <= now).Select(t => t.Key).ToList())
            {
                s.UsedTickets.Remove(gone);
            }

            fresh = s.UsedTickets.TryAdd(ticket.Nonce, ticket.ExpiresUnix);
        });

        if (!fresh)
        {
            return false;
        }

        try
        {
            _book.Accept(joiner, join.Name, join.Role, join.Urls, fromPrivateAddress);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning("Refused a ticket join from {ServerId}: {Reason}", joiner.ServerId, ex.Message);
            return false;
        }

        return true;
    }

    private IntroductionMessage Ticket(string forServerId, string introducerId)
    {
        var config = _config.Configuration;
        return new IntroductionMessage
        {
            Ticket = IntroductionTicket.Issue(_identity.Get(), forServerId, introducerId, _time.GetUtcNow()),
            Name = _config.LocalServerName,
            Role = config.Role,
            Urls = config.OwnUrls.ToList(),
        };
    }

    private static string TicketJoinText(IntroductionTicket ticket, PublicIdentity joiner) =>
        string.Join('\n', "ZOOID-TICKETJOIN-1", ticket.Nonce, ticket.IssuerId, joiner.ServerId, joiner.ExchangePublicKey, joiner.InstallMarker);
}
