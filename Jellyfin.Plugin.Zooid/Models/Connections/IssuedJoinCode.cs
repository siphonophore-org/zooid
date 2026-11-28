namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// A join code this server made.
/// </summary>
public sealed class IssuedJoinCode
{
    /// <summary>Gets or sets the code's ID, a hash of its secret, which the joiner sends instead of the secret.</summary>
    public string CodeId { get; set; } = string.Empty;

    /// <summary>Gets or sets the one-time secret.</summary>
    public string Secret { get; set; } = string.Empty;

    /// <summary>Gets or sets when the code stops working, in Unix seconds.</summary>
    public long ExpiresUnix { get; set; }

    /// <summary>Gets or sets a value indicating whether using the code connects at once. Otherwise the admin answers each join.</summary>
    public bool AcceptOnUse { get; set; } = true;

    /// <summary>Gets or sets the ID of the server that used it, once used.</summary>
    public string UsedBy { get; set; } = string.Empty;
}
