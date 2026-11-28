using System;
using System.Globalization;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// A source's signed word that one connection may read one of its files from a holder's pool cache.
/// The source gives it with the file's piece list, only to a connection it offers the file to, and the holder checks it
/// with the source's key, so a holder never serves a file the source would not.
/// </summary>
public static class FilePermit
{
    /// <summary>The header a permit comes from the source in. It goes to the holder in the signed query.</summary>
    public const string Header = "X-Zooid-Permit";

    /// <summary>How long a permit holds. It outlasts the piece list kept for a play.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>
    /// Makes a permit.
    /// </summary>
    /// <param name="issuer">The source's identity.</param>
    /// <param name="forServerId">The connection that may read the file.</param>
    /// <param name="fileId">The file's File ID.</param>
    /// <param name="now">The current time.</param>
    /// <returns>The permit, as text safe in a URL.</returns>
    public static string Make(ServerIdentity issuer, string forServerId, string fileId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(issuer);
        var expires = (now + Lifetime).ToUnixTimeSeconds();
        var signature = IdentityKeys.Sign(issuer, Text(PublicIdentity.Of(issuer).ServerId, forServerId, fileId, expires));
        return expires.ToString(CultureInfo.InvariantCulture) + "." + RequestSignature.Base64Url(Convert.FromBase64String(signature));
    }

    /// <summary>
    /// Checks a permit.
    /// </summary>
    /// <param name="permit">The permit, as text.</param>
    /// <param name="issuerId">The source's server ID.</param>
    /// <param name="issuerSigningKey">The source's signing public key.</param>
    /// <param name="forServerId">The connection that asks for the file.</param>
    /// <param name="fileId">The file's File ID.</param>
    /// <param name="now">The current time.</param>
    /// <returns><c>true</c> when the source signed it for that connection and file and it has not run out.</returns>
    public static bool Check(string? permit, string issuerId, string? issuerSigningKey, string forServerId, string fileId, DateTimeOffset now)
    {
        var dot = permit?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (dot <= 0
            || !long.TryParse(permit.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var expires)
            || expires <= now.ToUnixTimeSeconds()
            || expires > (now + Lifetime + Lifetime).ToUnixTimeSeconds())
        {
            return false;
        }

        var signature = permit![(dot + 1)..].Replace('-', '+').Replace('_', '/');
        signature = signature.PadRight(signature.Length + ((4 - (signature.Length % 4)) % 4), '=');
        return IdentityKeys.Verify(issuerSigningKey, Text(issuerId, forServerId, fileId, expires), signature);
    }

    private static byte[] Text(string issuerId, string forServerId, string fileId, long expires) =>
        Encoding.UTF8.GetBytes(string.Join('\n', "zooid/permit/1", issuerId, forServerId, fileId, expires.ToString(CultureInfo.InvariantCulture)));
}
