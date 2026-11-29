using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Signs and checks requests and answers between two connected servers with their pair key.
/// A signature covers everything that changes what a call does, so a request can be neither changed nor reused.
/// </summary>
public static class RequestSignature
{
    /// <summary>The header that carries the protocol a caller speaks.</summary>
    public const string ProtocolHeader = "X-Zooid-Protocol";

    /// <summary>The header that carries the oldest protocol a caller still speaks.</summary>
    public const string MinProtocolHeader = "X-Zooid-Min-Protocol";

    /// <summary>The header that carries the sender's server ID.</summary>
    public const string FromHeader = "X-Zooid-From";

    /// <summary>The header that carries the receiver's server ID.</summary>
    public const string ToHeader = "X-Zooid-To";

    /// <summary>The header that carries the one-time value of a request.</summary>
    public const string NonceHeader = "X-Zooid-Nonce";

    /// <summary>The header that carries the sender's time, in Unix seconds.</summary>
    public const string TimeHeader = "X-Zooid-Time";


    /// <summary>The header that carries the signature.</summary>
    public const string SignatureHeader = "X-Zooid-Sig";

    /// <summary>
    /// Builds the text a request signature covers.
    /// </summary>
    /// <param name="request">The parts of the request.</param>
    /// <returns>The canonical text.</returns>
    public static string CanonicalRequest(SignedRequestParts request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return string.Join(
            '\n',
            "ZOOID-REQ-1",
            request.Method.ToUpperInvariant(),
            request.Path,
            CanonicalQuery(request.Query),
            request.Range ?? string.Empty,
            request.BodySha256,
            request.From,
            request.To,
            request.Nonce,
            request.UnixTime.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Builds the text an answer signature covers. It names the request's nonce, so an answer fits one request only.
    /// </summary>
    /// <param name="answer">The parts of the answer.</param>
    /// <returns>The canonical text.</returns>
    public static string CanonicalAnswer(SignedAnswerParts answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return string.Join(
            '\n',
            "ZOOID-ANS-1",
            answer.Status.ToString(CultureInfo.InvariantCulture),
            answer.BodySha256,
            answer.From,
            answer.To,
            answer.RequestNonce,
            answer.UnixTime.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Signs canonical text with a pair key.
    /// </summary>
    /// <param name="key">The connection's request key.</param>
    /// <param name="canonical">The text from <see cref="CanonicalRequest"/> or <see cref="CanonicalAnswer"/>.</param>
    /// <returns>The signature, in base64url.</returns>
    public static string Sign(byte[] key, string canonical)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(canonical);
        var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
        return Base64Url(mac);
    }

    /// <summary>
    /// Checks a signature in fixed time.
    /// </summary>
    /// <param name="key">The connection's request key.</param>
    /// <param name="canonical">The text the signature should cover.</param>
    /// <param name="signature">The signature the caller sent.</param>
    /// <returns><c>true</c> when it matches.</returns>
    public static bool Verify(byte[] key, string canonical, string? signature)
    {
        if (string.IsNullOrEmpty(signature))
        {
            return false;
        }

        var expected = Encoding.ASCII.GetBytes(Sign(key, canonical));
        var given = Encoding.ASCII.GetBytes(signature);
        return CryptographicOperations.FixedTimeEquals(expected, given);
    }

    /// <summary>
    /// Hashes a body for a signature. An empty body has a hash too.
    /// </summary>
    /// <param name="body">The body bytes.</param>
    /// <returns>The SHA-256, as lowercase hex.</returns>
    public static string BodyHash(ReadOnlySpan<byte> body) => Convert.ToHexStringLower(SHA256.HashData(body));

    /// <summary>
    /// Sorts a query string so the order a client wrote it in never changes the signature.
    /// </summary>
    /// <param name="query">The raw query, with or without the leading question mark.</param>
    /// <returns>The pairs, sorted and joined with ampersands.</returns>
    public static string CanonicalQuery(string? query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return string.Empty;
        }

        var trimmed = query.StartsWith('?') ? query[1..] : query;
        IEnumerable<string> pairs = trimmed.Split('&', StringSplitOptions.RemoveEmptyEntries);
        return string.Join('&', pairs.OrderBy(p => p, StringComparer.Ordinal));
    }

    /// <summary>
    /// Makes a new one-time value for a request.
    /// </summary>
    /// <returns>16 random bytes, in base64url.</returns>
    public static string NewNonce() => Base64Url(RandomNumberGenerator.GetBytes(16));

    /// <summary>
    /// Encodes bytes as base64url with no padding.
    /// </summary>
    /// <param name="data">The bytes.</param>
    /// <returns>The text.</returns>
    public static string Base64Url(ReadOnlySpan<byte> data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Turns base64url text with no padding back into padded base64.
    /// </summary>
    /// <param name="text">The base64url text.</param>
    /// <returns>The same bytes as base64.</returns>
    public static string FromBase64Url(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '=');
    }
}
