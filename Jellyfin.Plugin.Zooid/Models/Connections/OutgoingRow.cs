namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// One join this server started that is still waiting.
/// </summary>
/// <param name="ServerId">The ID of the server whose code it used.</param>
/// <param name="Fingerprint">Its fingerprint.</param>
/// <param name="Url">The address in the code.</param>
/// <param name="LastAnswer">The last answer it gave.</param>
/// <param name="Code">The code, so the page can try again.</param>
public sealed record OutgoingRow(string ServerId, string Fingerprint, string Url, string LastAnswer, string Code);
