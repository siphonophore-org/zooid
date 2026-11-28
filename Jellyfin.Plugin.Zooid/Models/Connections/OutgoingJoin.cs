namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// A join this server started with another server's code, kept and tried again until that server answers or the code runs out.
/// </summary>
public sealed class OutgoingJoin
{
    /// <summary>Gets or sets the pasted code, as text.</summary>
    public string Code { get; set; } = string.Empty;

    /// <summary>Gets or sets the ID of the server that made the code.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the code's address may be on a private network.</summary>
    public bool AllowPrivateNetwork { get; set; }

    /// <summary>Gets or sets when this server last asked, in Unix seconds.</summary>
    public long LastAskedUnix { get; set; }

    /// <summary>Gets or sets the last reason the other server gave for waiting or refusing.</summary>
    public string LastAnswer { get; set; } = string.Empty;
}
