using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Names the connection on every request it passes on, so <see cref="ZooidSigningHandler"/> further down signs it.
/// A request that already names one keeps it.
/// </summary>
public sealed class ConnectionOptionHandler : DelegatingHandler
{
    private readonly Func<ConnectionKeys?> _keys;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionOptionHandler"/> class.
    /// </summary>
    /// <param name="keys">Reads the connection's current keys, or null when it is gone.</param>
    public ConnectionOptionHandler(Func<ConnectionKeys?> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        _keys = keys;
    }

    /// <inheritdoc />
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.Options.TryGetValue(ZooidSigningHandler.Connection, out _))
        {
            // An unsigned request would be refused anyway, so a gone connection is not sent at all.
            var keys = _keys() ?? throw new ReasonHttpException(TranslationKeys.ErrorNotConnected);
            request.Options.Set(ZooidSigningHandler.Connection, keys);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
