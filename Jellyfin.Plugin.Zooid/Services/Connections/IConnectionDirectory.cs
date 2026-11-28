namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Looks up the connections this server holds, for request checks.
/// </summary>
public interface IConnectionDirectory
{
    /// <summary>
    /// Finds a connection by the other server's ID.
    /// </summary>
    /// <param name="serverId">The other server's ID.</param>
    /// <returns>Its keys, or null when there is none.</returns>
    ConnectionKeys? Find(string serverId);

    /// <summary>
    /// Checks whether a server ID is blocked.
    /// </summary>
    /// <param name="serverId">The server ID.</param>
    /// <returns><c>true</c> when it is blocked.</returns>
    bool IsBlocked(string serverId);
}
