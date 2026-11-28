using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;

namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// An introduction carried from one server to another: the introduced server's signed ticket, its name, role, and addresses.
/// </summary>
public sealed class IntroductionMessage
{
    /// <summary>Gets or sets the introduced server's ticket.</summary>
    public IntroductionTicket? Ticket { get; set; }

    /// <summary>Gets or sets its name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets its role.</summary>
    public ServerRole Role { get; set; }

    /// <summary>Gets or sets its addresses, the main one first.</summary>
    public List<string> Urls { get; set; } = new();
}
