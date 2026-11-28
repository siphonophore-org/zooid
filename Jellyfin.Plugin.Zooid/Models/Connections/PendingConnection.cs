using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// A join or introduction waiting on this server's admin.
/// </summary>
public sealed class PendingConnection
{
    /// <summary>Gets or sets the kind of request.</summary>
    public PendingKind Kind { get; set; }

    /// <summary>Gets or sets the other server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets its name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets its role.</summary>
    public ServerRole Role { get; set; }

    /// <summary>Gets or sets its signing public key, in base64.</summary>
    public string SigningPublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets its key exchange public key, in base64.</summary>
    public string ExchangePublicKey { get; set; } = string.Empty;

    /// <summary>Gets or sets its install marker.</summary>
    public string InstallMarker { get; set; } = string.Empty;

    /// <summary>Gets or sets its addresses, Server URL first.</summary>
    public List<string> Urls { get; set; } = new();

    /// <summary>Gets or sets the server that made the introduction, or empty for a join.</summary>
    public string IntroducerId { get; set; } = string.Empty;

    /// <summary>Gets or sets, for an introduction to this server, the other server's signed ticket, as JSON.</summary>
    public string Ticket { get; set; } = string.Empty;

    /// <summary>Gets or sets, for an introduction ask, the server this one is asked to meet.</summary>
    public string ForServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets, for a join, the code it used.</summary>
    public string CodeId { get; set; } = string.Empty;

    /// <summary>Gets or sets when it arrived, in Unix seconds.</summary>
    public long ArrivedUnix { get; set; }

    /// <summary>Gets or sets a value indicating whether its addresses may be private network addresses.</summary>
    public bool AllowPrivateNetwork { get; set; }

    /// <summary>Gets or sets a value indicating whether the admin hid it.</summary>
    public bool Ignored { get; set; }

    /// <summary>Gets or sets a value indicating whether the admin accepted it and the last step still has to run.</summary>
    public bool Accepted { get; set; }
}
