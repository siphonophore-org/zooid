using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Connections;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Sends a join request to the server that made a code. Joins are the one call made before two servers share a key.
/// </summary>
public interface IJoinTransport
{
    /// <summary>
    /// Sends a join request.
    /// </summary>
    /// <param name="url">The address in the code.</param>
    /// <param name="allowPrivateNetwork">Whether the address may be on a private network.</param>
    /// <param name="request">The request.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The status and, on 200, the answer.</returns>
    Task<(int Status, JoinAnswer? Answer)> SendAsync(string url, bool allowPrivateNetwork, JoinRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Sends the last step of an introduction to the introduced server.
    /// </summary>
    /// <param name="url">The introduced server's address.</param>
    /// <param name="allowPrivateNetwork">Whether the address may be on a private network.</param>
    /// <param name="join">The join with the server's own ticket.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The status.</returns>
    Task<int> SendTicketJoinAsync(string url, bool allowPrivateNetwork, TicketJoin join, CancellationToken cancellationToken);
}
