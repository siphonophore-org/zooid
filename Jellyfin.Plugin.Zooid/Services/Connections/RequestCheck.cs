namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// The outcome of checking a signed request.
/// </summary>
/// <param name="Status">The HTTP status to answer with, 200 when the request passed.</param>
/// <param name="Reason">Why it was refused, for the log. Never sent to the caller.</param>
/// <param name="Connection">The connection the request came from, when it passed.</param>
public sealed record RequestCheck(int Status, string? Reason, ConnectionKeys? Connection)
{
    /// <summary>Gets a value indicating whether the request passed.</summary>
    public bool Passed => Status == 200 && Connection is not null;

    /// <summary>
    /// Makes a passing outcome.
    /// </summary>
    /// <param name="connection">The connection it came from.</param>
    /// <returns>The outcome.</returns>
    public static RequestCheck Pass(ConnectionKeys connection) => new(200, null, connection);

    /// <summary>
    /// Makes a refusal.
    /// </summary>
    /// <param name="status">The status to answer with.</param>
    /// <param name="reason">Why, for the log.</param>
    /// <returns>The outcome.</returns>
    public static RequestCheck Refuse(int status, string reason) => new(status, reason, null);
}
