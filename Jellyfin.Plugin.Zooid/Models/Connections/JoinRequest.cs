using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// What a server sends to the server whose join code it used.
/// </summary>
public sealed class JoinRequest
{
    /// <summary>Gets or sets the code's ID, a hash of its secret.</summary>
    public string CodeId { get; set; } = string.Empty;

    /// <summary>Gets or sets the joining server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets its signing public key, in base64.</summary>
    public string SigningPublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets its key exchange public key, in base64.</summary>
    public string ExchangePublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets its install marker.</summary>
    public string InstallMarker { get; set; } = string.Empty;

    /// <summary>Gets or sets its name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets its role.</summary>
    public ServerRole Role { get; set; }

    /// <summary>Gets or sets its addresses, the main one first.</summary>
    public List<string> Urls { get; set; } = new();

    /// <summary>Gets or sets the proof that it holds the code's secret, tied to both servers' keys.</summary>
    public string Proof { get; set; } = string.Empty;
}
