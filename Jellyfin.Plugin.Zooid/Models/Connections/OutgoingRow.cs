namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// One join this server started that is still waiting. The code itself stays on the server.
/// </summary>
/// <param name="ServerId">The ID of the server whose code it used.</param>
/// <param name="Fingerprint">Its fingerprint.</param>
/// <param name="Url">The address in the code.</param>
/// <param name="LastAnswer">The last answer it gave.</param>
/// <param name="LastAskedUnix">When this server last asked, in Unix seconds.</param>
/// <param name="ExpiresUnix">When the code runs out, in Unix seconds.</param>
public sealed record OutgoingRow(string ServerId, string Fingerprint, string Url, string LastAnswer, long LastAskedUnix, long ExpiresUnix);
