using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;

namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// The last step of an introduction: the server that accepted it joins the introduced server with that server's own ticket.
/// </summary>
public sealed class TicketJoin
{
    /// <summary>Gets or sets the ticket the introduced server issued.</summary>
    public IntroductionTicket? Ticket { get; set; }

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

    /// <summary>Gets or sets its addresses.</summary>
    public List<string> Urls { get; set; } = new();

    /// <summary>Gets or sets its signature over the ticket's nonce and both IDs, proving it holds its key.</summary>
    public string Signature { get; set; } = string.Empty;
}
