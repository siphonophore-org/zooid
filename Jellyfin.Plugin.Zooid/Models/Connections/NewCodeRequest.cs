namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// The Connections page asking for a new join code.
/// </summary>
/// <param name="Url">The address joiners call, or null for this server's main address.</param>
/// <param name="AcceptOnUse">Whether using the code connects at once.</param>
public sealed record NewCodeRequest(string? Url, bool AcceptOnUse = true);
