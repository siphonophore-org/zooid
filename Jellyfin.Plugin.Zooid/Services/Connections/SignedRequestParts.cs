namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// The parts of a request that its signature covers.
/// </summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The path, from the first slash, with no query.</param>
/// <param name="Query">The raw query string, or null.</param>
/// <param name="Range">The Range header, or null.</param>
/// <param name="BodySha256">The SHA-256 of the body, as lowercase hex.</param>
/// <param name="From">The sender's server ID.</param>
/// <param name="To">The receiver's server ID.</param>
/// <param name="Counter">The connection's rekey counter.</param>
/// <param name="Nonce">The request's one-time value.</param>
/// <param name="UnixTime">The sender's time, in Unix seconds.</param>
public sealed record SignedRequestParts(
    string Method,
    string Path,
    string? Query,
    string? Range,
    string BodySha256,
    string From,
    string To,
    int Counter,
    string Nonce,
    long UnixTime);
