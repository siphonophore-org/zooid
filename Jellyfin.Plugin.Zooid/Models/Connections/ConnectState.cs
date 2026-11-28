using System.Collections.Generic;

namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// Everything about connections that is still being made: join codes, joins and introductions waiting on an answer.
/// It is kept in its own encrypted file, apart from <c>sync.db</c>.
/// </summary>
public sealed class ConnectState
{
    /// <summary>Gets or sets the join codes this server made that are still open.</summary>
    public List<IssuedJoinCode> Codes { get; set; } = new();

    /// <summary>Gets or sets the joins this server started with another's code, still waiting to finish.</summary>
    public List<OutgoingJoin> Outgoing { get; set; } = new();

    /// <summary>Gets or sets the joins and introductions waiting on this server's admin.</summary>
    public List<PendingConnection> Pending { get; set; } = new();

    /// <summary>Gets or sets the nonces of introduction tickets this server issued and has seen used, each with when its ticket runs out, in Unix seconds.</summary>
    public Dictionary<string, long> UsedTickets { get; set; } = new();
}
