using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Makes join codes, answers joins from servers that use them, and finishes joins this server starts.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class JoinService
{
    private readonly IdentityStore _identity;
    private readonly ConnectStore _store;
    private readonly ConnectionBook _book;
    private readonly IPluginConfigurationManager _config;
    private readonly IJoinTransport _transport;
    private readonly TimeProvider _time;
    private readonly ILogger<JoinService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="JoinService"/> class.
    /// </summary>
    /// <param name="identity">This server's identity.</param>
    /// <param name="store">Codes and joins still being made.</param>
    /// <param name="book">The connections.</param>
    /// <param name="config">Reads this server's own addresses, role, and block list.</param>
    /// <param name="transport">Sends join requests.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">Writes log entries.</param>
    public JoinService(IdentityStore identity, ConnectStore store, ConnectionBook book, IPluginConfigurationManager config, IJoinTransport transport, TimeProvider time, ILogger<JoinService> logger)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(book);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _identity = identity;
        _store = store;
        _book = book;
        _config = config;
        _transport = transport;
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Gets the ID of a code, which a joiner sends in place of its secret.
    /// </summary>
    /// <param name="secret">The code's secret.</param>
    /// <returns>The ID.</returns>
    public static string CodeIdOf(string secret) =>
        RequestSignature.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(secret)).AsSpan(0, 12));

    /// <summary>
    /// Makes a join code for this server.
    /// </summary>
    /// <param name="url">The address the joiner should call. Empty uses this server's main address.</param>
    /// <param name="acceptOnUse">Whether using the code connects at once.</param>
    /// <returns>The code.</returns>
    public JoinCode MakeCode(string? url, bool acceptOnUse)
    {
        var address = string.IsNullOrWhiteSpace(url) ? _config.Configuration.OwnUrls.FirstOrDefault() : url.Trim();
        if (string.IsNullOrWhiteSpace(address))
        {
            throw new ReasonException(TranslationKeys.ErrorSetAddressFirst);
        }

        var now = _time.GetUtcNow();
        var code = new JoinCode(_identity.ServerId(), address.TrimEnd('/'), SecretCompare.NewTokenBase64Url(24), (now + JoinCode.Lifetime).ToUnixTimeSeconds());
        _store.Update(s =>
        {
            s.Codes.RemoveAll(c => c.ExpiresUnix <= now.ToUnixTimeSeconds());
            s.Codes.Add(new IssuedJoinCode { CodeId = CodeIdOf(code.Secret), Secret = code.Secret, ExpiresUnix = code.ExpiresUnix, AcceptOnUse = acceptOnUse });
        });
        return code;
    }

    /// <summary>
    /// Answers a join from a server that used one of this server's codes.
    /// </summary>
    /// <param name="request">The join request.</param>
    /// <param name="fromPrivateAddress">Whether the request came from a private network address, so the joiner's own private addresses may be called back.</param>
    /// <returns>The outcome.</returns>
    public JoinOutcome Answer(JoinRequest request, bool fromPrivateAddress)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        var code = _store.Load().Codes.FirstOrDefault(c => string.Equals(c.CodeId, request.CodeId, StringComparison.Ordinal));
        if (code is null || code.ExpiresUnix <= now)
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinRefusedNoCode));
        }

        if (code.UsedBy.Length > 0 && !string.Equals(code.UsedBy, request.ServerId, StringComparison.Ordinal))
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinRefusedCodeUsed));
        }

        var joiner = new PublicIdentity(request.ServerId, request.SigningPublicKey, request.ExchangePublicKey, request.InstallMarker);
        if (!joiner.IsGenuine)
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinRefusedWrongKey));
        }

        if (_config.Configuration.BlockedServerIds.Contains(joiner.ServerId, StringComparer.Ordinal))
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinRefusedBlocked));
        }

        var host = PublicIdentity.Of(_identity.Get());
        var secret = Encoding.ASCII.GetBytes(code.Secret);
        if (!JoinProof.Same(JoinProof.Joiner(secret, host.ServerId, joiner), request.Proof))
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinRefusedBadProof));
        }

        var accepted = code.AcceptOnUse || _book.Find(joiner.ServerId)?.Identity?.Accepted == true;
        if (!accepted)
        {
            Hold(request, now, fromPrivateAddress);
            return new JoinOutcome(202, null, ReasonText.Of(TranslationKeys.JoinWaitingForAdmin));
        }

        try
        {
            _book.Accept(joiner, request.Name, request.Role, request.Urls, fromPrivateAddress);
        }
        catch (InvalidOperationException ex)
        {
            return JoinOutcome.Refused(ReasonText.Of(ex));
        }

        _store.Update(s =>
        {
            foreach (var c in s.Codes.Where(c => c.CodeId == code.CodeId))
            {
                c.UsedBy = joiner.ServerId;
            }

            s.Pending.RemoveAll(p => p.Kind == PendingKind.Join && p.ServerId == joiner.ServerId);
        });

        var config = _config.Configuration;
        return new JoinOutcome(200, new JoinAnswer
        {
            ServerId = host.ServerId,
            SigningPublicKey = host.SigningPublicKey,
            ExchangePublicKey = host.ExchangePublicKey,
            InstallMarker = host.InstallMarker,
            Name = _config.LocalServerName,
            Role = config.Role,
            Urls = config.OwnUrls.ToList(),
            Proof = JoinProof.Host(secret, host, joiner),
        }, null);
    }

    /// <summary>
    /// Starts or retries a join with another server's code.
    /// </summary>
    /// <param name="codeText">The pasted code.</param>
    /// <param name="allowPrivateNetwork">Whether the code's address may be on a private network.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome as this server sees it.</returns>
    public async Task<JoinOutcome> JoinAsync(string codeText, bool allowPrivateNetwork, CancellationToken cancellationToken)
    {
        var code = JoinCode.Decode(codeText);
        if (code is null)
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinNotACode));
        }

        var now = _time.GetUtcNow();
        if (code.Expired(now))
        {
            Forget(codeText);
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinCodeRanOut));
        }

        var identity = _identity.Get();
        var me = PublicIdentity.Of(identity);
        if (string.Equals(code.ServerId, me.ServerId, StringComparison.Ordinal))
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinCodeOwn));
        }

        var config = _config.Configuration;

        // The other server calls back at these addresses, so a join without one would leave it unable to reach this server.
        if (config.OwnUrls.Count == 0)
        {
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.ErrorSetAddressFirst));
        }

        var request = new JoinRequest
        {
            CodeId = CodeIdOf(code.Secret),
            ServerId = me.ServerId,
            SigningPublicKey = me.SigningPublicKey,
            ExchangePublicKey = me.ExchangePublicKey,
            InstallMarker = me.InstallMarker,
            Name = _config.LocalServerName,
            Role = config.Role,
            Urls = config.OwnUrls.ToList(),
        };

        _store.Update(s =>
        {
            s.Outgoing.RemoveAll(o => o.ServerId == code.ServerId);
            s.Outgoing.Add(new OutgoingJoin { Code = codeText.Trim(), ServerId = code.ServerId, AllowPrivateNetwork = allowPrivateNetwork });
        });

        request.Proof = JoinProof.Joiner(code.SecretBytes(), code.ServerId, me);
        var (status, answer) = await _transport.SendAsync(code.Url, allowPrivateNetwork, request, cancellationToken).ConfigureAwait(false);
        if (status == 202)
        {
            Note(codeText, now, ReasonText.Of(TranslationKeys.JoinWaitingForOtherAdmin));
            return new JoinOutcome(202, null, ReasonText.Of(TranslationKeys.JoinWaitingForOtherAdmin));
        }

        if (status is 400 or 503)
        {
            Note(codeText, now, ReasonText.Of(TranslationKeys.JoinOtherUnreachable));
            return new JoinOutcome(503, null, ReasonText.Of(TranslationKeys.JoinOtherUnreachableRetry));
        }

        if (status != 200 || answer is null)
        {
            Note(codeText, now, ReasonText.Of(TranslationKeys.JoinOtherRefused));
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinOtherRefused));
        }

        var host = new PublicIdentity(answer.ServerId, answer.SigningPublicKey, answer.ExchangePublicKey, answer.InstallMarker);
        if (!host.IsGenuine || !string.Equals(host.ServerId, code.ServerId, StringComparison.Ordinal))
        {
            _logger.LogWarning("The server at {Url} answered a join with an ID its code did not name", FormatUtilities.SanitizeForLog(code.Url));
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinWrongServer));
        }

        if (!JoinProof.Same(JoinProof.Host(code.SecretBytes(), host, me), answer.Proof))
        {
            _logger.LogWarning("The server at {Url} answered a join without a valid proof", FormatUtilities.SanitizeForLog(code.Url));
            return JoinOutcome.Refused(ReasonText.Of(TranslationKeys.JoinUnproven));
        }

        var urls = answer.Urls.Count > 0 ? answer.Urls : new() { code.Url };
        _book.Accept(host, answer.Name, answer.Role, urls, allowPrivateNetwork);
        Forget(codeText);
        return new JoinOutcome(200, answer, null);
    }

    /// <summary>
    /// Tries again every join still waiting on another server, and drops the ones whose code ran out.
    /// </summary>
    /// <param name="cancellationToken">Cancels the calls.</param>
    /// <returns>A task that completes when every join was tried.</returns>
    public async Task RetryOutgoingAsync(CancellationToken cancellationToken)
    {
        foreach (var join in _store.Load().Outgoing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await JoinAsync(join.Code, join.AllowPrivateNetwork, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Tries again one join still waiting on another server.
    /// </summary>
    /// <param name="serverId">The ID of the server whose code it used.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The outcome, or null when no join waits on that server.</returns>
    public async Task<JoinOutcome?> RetryOutgoingAsync(string serverId, CancellationToken cancellationToken)
    {
        var join = _store.Load().Outgoing.Find(o => o.ServerId == serverId);
        return join is null ? null : await JoinAsync(join.Code, join.AllowPrivateNetwork, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Stops a join still waiting on another server.
    /// </summary>
    /// <param name="serverId">The ID of the server whose code it used.</param>
    /// <returns><c>true</c> when a join was stopped.</returns>
    public bool WithdrawOutgoing(string serverId)
    {
        var removed = 0;
        _store.Update(s => removed = s.Outgoing.RemoveAll(o => o.ServerId == serverId));
        return removed > 0;
    }

    private void Hold(JoinRequest request, long now, bool fromPrivateAddress)
    {
        _store.Update(s =>
        {
            s.Pending.RemoveAll(p => p.Kind == PendingKind.Join && p.ServerId == request.ServerId);
            s.Pending.Add(new PendingConnection
            {
                Kind = PendingKind.Join,
                ServerId = request.ServerId,
                Name = request.Name,
                Role = request.Role,
                SigningPublicKey = request.SigningPublicKey,
                ExchangePublicKey = request.ExchangePublicKey,
                InstallMarker = request.InstallMarker,
                Urls = request.Urls.ToList(),
                CodeId = request.CodeId,
                ArrivedUnix = now,
                AllowPrivateNetwork = fromPrivateAddress,
            });
        });
    }

    private void Note(string codeText, DateTimeOffset now, string answer) =>
        _store.Update(s =>
        {
            foreach (var o in s.Outgoing.Where(o => o.Code == codeText.Trim()))
            {
                o.LastAskedUnix = now.ToUnixTimeSeconds();
                o.LastAnswer = answer;
            }
        });

    private void Forget(string codeText) => _store.Update(s => s.Outgoing.RemoveAll(o => o.Code == codeText.Trim()));
}
