using System;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// A source's signed word that one server is its accepted connection that is on.
/// The source gives it only to that server, about that server, and a holder checks it with the source's key before it names the source's titles.
/// </summary>
public static class ConnectionVouch
{
    /// <summary>How long a vouch holds.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Makes a vouch.
    /// </summary>
    /// <param name="issuer">The source's identity.</param>
    /// <param name="forServerId">The connection the vouch is about, which is the one it is given to.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The vouch, as text safe in a URL.</returns>
    public static string Make(ServerIdentity issuer, string forServerId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        ArgumentException.ThrowIfNullOrEmpty(forServerId);
        var expires = (now + Lifetime).ToUnixTimeSeconds();
        var signature = IdentityKeys.Sign(issuer, Text(PublicIdentity.Of(issuer).ServerId, forServerId, expires));
        return expires.ToString(CultureInfo.InvariantCulture) + "." + RequestSignature.Base64Url(Convert.FromBase64String(signature));
    }

    /// <summary>
    /// Checks a vouch. An end further ahead than two lifetimes is refused, which leaves room for the source's clock to run ahead.
    /// </summary>
    /// <param name="vouch">The vouch, as text.</param>
    /// <param name="issuerId">The source's server ID.</param>
    /// <param name="issuerSigningKey">The source's signing public key.</param>
    /// <param name="forServerId">The server that shows the vouch.</param>
    /// <param name="now">The current time.</param>
    /// <returns><c>true</c> when the source signed it about that server and it has not run out.</returns>
    public static bool Check(string? vouch, string issuerId, string? issuerSigningKey, string forServerId, DateTimeOffset now)
    {
        if (ExpiresOf(vouch) is not { } expires
            || expires <= now
            || expires > now + Lifetime + Lifetime)
        {
            return false;
        }

        var dot = vouch!.IndexOf('.', StringComparison.Ordinal);
        return IdentityKeys.Verify(issuerSigningKey, Text(issuerId, forServerId, expires.ToUnixTimeSeconds()), RequestSignature.FromBase64Url(vouch[(dot + 1)..]));
    }

    /// <summary>
    /// Reads when a vouch runs out, without checking its signature.
    /// </summary>
    /// <param name="vouch">The vouch, as text.</param>
    /// <returns>When it runs out, or null when it is not a vouch.</returns>
    public static DateTimeOffset? ExpiresOf(string? vouch)
    {
        var dot = vouch?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (dot <= 0
            || dot == vouch!.Length - 1
            || !long.TryParse(vouch.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            || expires > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
        {
            return null;
        }

        return DateTimeOffset.FromUnixTimeSeconds(expires);
    }

    private static byte[] Text(string issuerId, string forServerId, long expires) =>
        Encoding.UTF8.GetBytes(string.Join('\n', "zooid/vouch/1", issuerId, forServerId, expires.ToString(CultureInfo.InvariantCulture)));
}
