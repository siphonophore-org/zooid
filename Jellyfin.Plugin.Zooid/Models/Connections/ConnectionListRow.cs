namespace Jellyfin.Plugin.Zooid.Models.Connections;

/// <summary>
/// One row of the Connections table: a connection, a join or introduction that waits here, a join this server started, or a blocked server.
/// </summary>
public sealed class ConnectionListRow
{
    /// <summary>Gets or sets the row's key, unique in the table: its state and server ID.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the row's state: Connected, Off, Waiting, Ignored, Joining, or Blocked.</summary>
    public string State { get; set; } = string.Empty;

    /// <summary>Gets or sets the other server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets its fingerprint, or empty when its ID is malformed.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Gets or sets its name here, or the address of a join this server started.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets its role, Server or Depot, for a connection.</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Gets or sets its address.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets Pull, Push, or Sync, for a connection.</summary>
    public string Direction { get; set; } = string.Empty;

    /// <summary>Gets or sets its rank among the connections, from 1, or 0 for any other row.</summary>
    public int Rank { get; set; }

    /// <summary>Gets or sets a value indicating whether it manages this server.</summary>
    public bool IsManager { get; set; }

    /// <summary>Gets or sets a value indicating whether that server names this one as its manager.</summary>
    public bool ManagedHere { get; set; }

    /// <summary>Gets or sets, for a row that waits here, Join, IntroduceAsk, or Introduction.</summary>
    public string PendingKind { get; set; } = string.Empty;

    /// <summary>Gets or sets, for an introduction, the name of the server that made it.</summary>
    public string IntroducerName { get; set; } = string.Empty;

    /// <summary>Gets or sets, for an introduction, the ID of the server that made it.</summary>
    public string IntroducerId { get; set; } = string.Empty;

    /// <summary>Gets or sets, for a join this server started, the last answer it got.</summary>
    public string LastAnswer { get; set; } = string.Empty;

    /// <summary>Gets or sets when the row last changed, in Unix seconds: when a wait arrived, or a started join last asked.</summary>
    public long AtUnix { get; set; }

    /// <summary>Gets or sets, for a join this server started, when its code runs out, in Unix seconds.</summary>
    public long ExpiresUnix { get; set; }
}
