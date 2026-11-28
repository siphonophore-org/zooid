namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// The parts of an answer that its signature covers.
/// </summary>
/// <param name="Status">The HTTP status code.</param>
/// <param name="BodySha256">The SHA-256 of the body, as lowercase hex.</param>
/// <param name="From">The answering server's ID.</param>
/// <param name="To">The asking server's ID.</param>
/// <param name="RequestNonce">The nonce of the request this answers.</param>
/// <param name="UnixTime">The answering server's time, in Unix seconds.</param>
public sealed record SignedAnswerParts(
    int Status,
    string BodySha256,
    string From,
    string To,
    string RequestNonce,
    long UnixTime);
