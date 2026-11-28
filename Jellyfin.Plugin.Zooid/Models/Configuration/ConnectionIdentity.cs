namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// The other server's identity as this server accepted it, and the connection's rekey state.
/// </summary>
public class ConnectionIdentity
{
    /// <summary>Gets or sets the other server's ID, a hash of its signing key.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets its signing public key, in base64.</summary>
    public string SigningPublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets its key exchange public key, in base64.</summary>
    public string ExchangePublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets its install marker, to spot a clone.</summary>
    public string InstallMarker { get; set; } = string.Empty;

    /// <summary>Gets or sets its role.</summary>
    public ServerRole Role { get; set; } = ServerRole.Server;

    /// <summary>Gets or sets the connection's rekey counter.</summary>
    public int Counter { get; set; }

    /// <summary>Gets or sets the counter before the last rekey, accepted until <see cref="PreviousCounterUntilUtc"/>, or -1 for none.</summary>
    public int PreviousCounter { get; set; } = -1;

    /// <summary>Gets or sets when the previous counter stops working, in UTC.</summary>
    public System.DateTime? PreviousCounterUntilUtc { get; set; }

    /// <summary>Gets or sets a value indicating whether this server's admin accepted the connection.</summary>
    public bool Accepted { get; set; }
}
