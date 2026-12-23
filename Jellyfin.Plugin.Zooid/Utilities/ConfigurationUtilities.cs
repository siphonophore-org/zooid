using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Configuration;

namespace Jellyfin.Plugin.Zooid.Utilities;

/// <summary>
/// Checks Server URLs and connections against the SSRF rules.
/// </summary>
public static class ConfigurationUtilities
{
    private static readonly SsrfGuard PublicGuard = new(allowPrivateNetwork: false, requireHttpsForPublic: true);

    private static readonly SsrfGuard PrivateGuard = new(allowPrivateNetwork: true, requireHttpsForPublic: true);

    /// <summary>
    /// Whether at least one server entry is one this server pulls from.
    /// </summary>
    /// <param name="config">The plugin settings holding the server entries.</param>
    /// <returns><c>true</c> when a connected source is set up.</returns>
    public static bool HasValidAuthConfiguration(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return config.GetPullServers().Count > 0;
    }

    /// <summary>
    /// Checks a Server URL before this server calls it. Only http and https are allowed, an address no server lives at is refused,
    /// and plain http reaches only loopback and private addresses, since every call and file would travel unencrypted.
    /// </summary>
    /// <param name="url">The Server URL to check.</param>
    /// <param name="allowPrivateNetwork">Whether a loopback, LAN, or carrier NAT address is allowed.</param>
    /// <returns>Why the URL is refused, as a sentence, or <c>null</c> when it may be called.</returns>
    public static string? ValidateServerUrlForSsrf(string url, bool allowPrivateNetwork = true)
        => ClimbsOut(url) ? PathRefusal() : Sentence(Guard(allowPrivateNetwork).ValidateUrl(url));

    /// <summary>
    /// Checks a Server URL as <see cref="ValidateServerUrlForSsrf"/> does, and also every address its name resolves to.
    /// </summary>
    /// <param name="url">The Server URL to check.</param>
    /// <param name="allowPrivateNetwork">Whether a loopback, LAN, or carrier NAT address is allowed.</param>
    /// <param name="cancellationToken">Cancels the name lookup.</param>
    /// <returns>Why the URL is refused, as a sentence, or <c>null</c> when it may be called.</returns>
    public static async Task<string?> ValidateServerUrlForSsrfAsync(string url, bool allowPrivateNetwork, CancellationToken cancellationToken = default)
        => ClimbsOut(url) ? PathRefusal() : Sentence(await Guard(allowPrivateNetwork).ValidateUrlAsync(url, allowUnresolved: allowPrivateNetwork, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Creates the handler for calls to another server, which checks each address at the moment of connecting.
    /// It never uses a proxy, since the check would then see the proxy's address and not the server's, and hands over bytes as sent, since answers are signed.
    /// </summary>
    /// <param name="allowPrivateNetwork">Whether a loopback, LAN, or carrier NAT address is allowed.</param>
    /// <returns>A new handler, which the caller owns.</returns>
    public static SocketsHttpHandler CreateServerHandler(bool allowPrivateNetwork)
        => Guard(allowPrivateNetwork).CreateHandler(Services.Queue.HintProtocol.ConnectTimeout, DecompressionMethods.None);

    // A path with a parent or current folder step is refused before it is read as a URL, which would fold the step away.
    private static bool ClimbsOut(string? url)
        => !string.IsNullOrEmpty(url) && (url.Contains("..", StringComparison.Ordinal) || url.Contains("./", StringComparison.Ordinal));

    private static SsrfGuard Guard(bool allowPrivateNetwork) => allowPrivateNetwork ? PrivateGuard : PublicGuard;

    private static string? Sentence(string? refusal)
        => string.IsNullOrEmpty(refusal) ? null : char.ToUpperInvariant(refusal[0]) + refusal[1..];

    // Why a URL that climbs out of its path is refused, in the language Stolon's own refusals take.
    private static string PathRefusal() => StolonTranslations.Get(TranslationKeys.UrlBadPath, StolonTranslations.CurrentLanguage);
}
