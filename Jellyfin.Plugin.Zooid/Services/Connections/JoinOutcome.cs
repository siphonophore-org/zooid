using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// How a join request was answered.
/// </summary>
/// <param name="Status">200 when connected, 202 while the admin decides, 403 when refused.</param>
/// <param name="Answer">The host's identity and proof, when connected.</param>
/// <param name="Reason">Why it was refused or is waiting, for the log and the joiner's page.</param>
public sealed record JoinOutcome(int Status, JoinAnswer? Answer, string? Reason)
{
    /// <summary>Gets a refusal. Every refusal looks the same to the joiner.</summary>
    /// <param name="reason">Why, for this server's log.</param>
    /// <returns>The outcome.</returns>
    public static JoinOutcome Refused(string reason) => new(403, null, reason);
}
