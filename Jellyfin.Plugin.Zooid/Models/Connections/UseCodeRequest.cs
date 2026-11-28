namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// The Connections page joining another server with its code.
/// </summary>
/// <param name="Code">The pasted code.</param>
/// <param name="AllowPrivateNetwork">Whether the code's address may be on a private network.</param>
public sealed record UseCodeRequest(string Code, bool AllowPrivateNetwork);
