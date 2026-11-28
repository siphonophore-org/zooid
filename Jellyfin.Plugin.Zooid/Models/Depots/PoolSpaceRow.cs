namespace Jellyfin.Plugin.Zooid.Models.Depots;

/// <summary>
/// One server in the Storage tool's Space table: this server or a connection, with the pool cache it has.
/// </summary>
public sealed class PoolSpaceRow
{
    /// <summary>Gets or sets the server's ID.</summary>
    public string ServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the server's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the row is this server.</summary>
    public bool IsThisServer { get; set; }

    /// <summary>Gets or sets a value indicating whether the server is a depot.</summary>
    public bool IsDepot { get; set; }

    /// <summary>Gets or sets a value indicating whether the server has a pool cache, as it last answered.</summary>
    public bool HasPool { get; set; }

    /// <summary>Gets or sets what its pool cache holds, in bytes.</summary>
    public long UsedBytes { get; set; }

    /// <summary>Gets or sets the most its pool cache may hold, in bytes.</summary>
    public long PoolBytes { get; set; }
}
