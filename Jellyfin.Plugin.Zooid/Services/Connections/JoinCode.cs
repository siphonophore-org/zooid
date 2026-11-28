using System;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// A one-time code that starts a connection. It names the server that made it, so the joiner can check that server's key.
/// </summary>
/// <param name="ServerId">The ID of the server that made the code.</param>
/// <param name="Url">The address the joiner calls.</param>
/// <param name="Secret">The one-time secret, in base64url.</param>
/// <param name="ExpiresUnix">When the code stops working, in Unix seconds.</param>
public sealed record JoinCode(
    [property: JsonPropertyName("i")] string ServerId,
    [property: JsonPropertyName("u")] string Url,
    [property: JsonPropertyName("s")] string Secret,
    [property: JsonPropertyName("e")] long ExpiresUnix)
{
    /// <summary>The text every join code starts with.</summary>
    public const string Prefix = "zooid1.";

    /// <summary>How long a new join code lasts.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    /// <summary>
    /// Writes the code as text to paste.
    /// </summary>
    /// <returns>The code, starting with <see cref="Prefix"/>.</returns>
    public string Encode() => Prefix + RequestSignature.Base64Url(JsonSerializer.SerializeToUtf8Bytes(this));

    /// <summary>
    /// Reads a pasted code. Anything that is not a whole, well formed code reads as null.
    /// </summary>
    /// <param name="text">The pasted text.</param>
    /// <returns>The code, or null.</returns>
    public static JoinCode? Decode(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !trimmed.StartsWith(Prefix, StringComparison.Ordinal) || trimmed.Length > 2048)
        {
            return null;
        }

        try
        {
            var body = trimmed[Prefix.Length..].Replace('-', '+').Replace('_', '/');
            body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');
            var code = JsonSerializer.Deserialize<JoinCode>(Convert.FromBase64String(body));
            if (code is null || !ServerIds.WellFormed(code.ServerId) || string.IsNullOrEmpty(code.Url) || string.IsNullOrEmpty(code.Secret) || code.Secret.Length < 22)
            {
                return null;
            }

            return code;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Checks whether the code has run out.
    /// </summary>
    /// <param name="now">The current time.</param>
    /// <returns><c>true</c> once it is past its expiry.</returns>
    public bool Expired(DateTimeOffset now) => now.ToUnixTimeSeconds() >= ExpiresUnix;

    /// <summary>
    /// Gets the secret as bytes for <see cref="JoinProof"/>.
    /// </summary>
    /// <returns>The secret's bytes.</returns>
    public byte[] SecretBytes() => Encoding.ASCII.GetBytes(Secret);
}
