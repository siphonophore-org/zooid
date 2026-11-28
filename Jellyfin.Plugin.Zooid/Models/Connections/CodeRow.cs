namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// One open join code, without its secret.
/// </summary>
/// <param name="CodeId">The code's ID.</param>
/// <param name="ExpiresUnix">When it stops working, in Unix seconds.</param>
/// <param name="AcceptOnUse">Whether using it connects at once.</param>
/// <param name="Used">Whether a server used it.</param>
public sealed record CodeRow(string CodeId, long ExpiresUnix, bool AcceptOnUse, bool Used);
