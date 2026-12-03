using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Jellyfin.Plugin.Zooid.Utilities;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Clients;

/// <summary>
/// Calls a connected server's manage routes: what it shows its manager, a save of its cache settings or one of its
/// connections, the libraries one of its connections offers it, and the notice that this server manages it.
/// </summary>
public partial class SourceServerClient
{
    /// <summary>The route a server answers its manager on.</summary>
    public const string ManagePath = "/Zooid/Manage";

    /// <summary>
    /// Reads what the connected server shows its manager.
    /// </summary>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>What it shows, or null when it answers that it does not name this server as its manager.</returns>
    /// <exception cref="HttpRequestException">The server failed or refused for another reason, such as its address lock.</exception>
    public virtual async Task<ManagedServer?> GetManagedAsync(CancellationToken cancellationToken = default)
    {
        var (status, parsed, body) = await PeerRequestAsync<ManagedServer>(HttpMethod.Get, ManagePath, null, cancellationToken).ConfigureAwait(false);
        // Only its own answer says it is not managed here. A bare 403 is the signature check or the address lock.
        if (status == 403 && ReasonText.Is(ReasonText.FromBody(body), TranslationKeys.ManageNotManager))
        {
            return null;
        }

        return status is >= 200 and < 300 && parsed is not null
            ? parsed
            : throw new ReasonHttpException(TranslationKeys.PeerAnsweredTo, (System.Net.HttpStatusCode)status, status, "manage", ReasonText.FromBody(body));
    }

    /// <summary>
    /// Saves cache settings on the connected server, as its manager.
    /// </summary>
    /// <param name="cache">The cache settings.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that ends once it saved.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed, with its reason.</exception>
    public virtual async Task SaveManagedCacheAsync(ManagedCacheSettings cache, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cache);
        await SendManageAsync(HttpMethod.Post, ManagePath + "/Cache", cache, "manage cache", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Saves an edit of one of the connected server's connections, as its manager.
    /// </summary>
    /// <param name="serverId">The connection's server ID there.</param>
    /// <param name="edit">The edit.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that ends once it saved.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed, with its reason.</exception>
    public virtual async Task SaveManagedConnectionAsync(string serverId, ManagedConnectionEdit edit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serverId);
        ArgumentNullException.ThrowIfNull(edit);
        await SendManageAsync(HttpMethod.Post, ManagePath + "/Connections/" + Uri.EscapeDataString(serverId), edit, "manage connection", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads the libraries one of the connected server's connections offers it, as its manager.
    /// </summary>
    /// <param name="serverId">The connection's server ID there.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The libraries.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed, with its reason.</exception>
    public virtual async Task<List<LibraryDto>> GetManagedLibrariesAsync(string serverId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(serverId);
        var (status, parsed, body) = await PeerRequestAsync<List<LibraryDto>>(HttpMethod.Get, ManagePath + "/Connections/" + Uri.EscapeDataString(serverId) + "/Libraries", null, cancellationToken).ConfigureAwait(false);
        return status is >= 200 and < 300 && parsed is not null
            ? parsed
            : throw new ReasonHttpException(TranslationKeys.PeerAnsweredTo, (System.Net.HttpStatusCode)status, status, "manage libraries", ReasonText.FromBody(body));
    }

    /// <summary>
    /// Tells the connected server whether this server names it as its manager.
    /// </summary>
    /// <param name="manages">Whether it manages this server.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>A task that ends once it took the notice.</returns>
    /// <exception cref="HttpRequestException">The server refused or failed.</exception>
    public virtual async Task SendManageNoticeAsync(bool manages, CancellationToken cancellationToken = default)
        => await SendManageAsync(HttpMethod.Post, ManagePath + "/Notice", new ManageNotice { Manages = manages }, "manage notice", cancellationToken).ConfigureAwait(false);

    private async Task SendManageAsync(HttpMethod method, string path, object body, string what, CancellationToken cancellationToken)
    {
        var (status, _, answer) = await PeerRequestAsync<object>(method, path, body, cancellationToken).ConfigureAwait(false);
        if (status is < 200 or >= 300)
        {
            throw new ReasonHttpException(TranslationKeys.PeerAnsweredTo, (System.Net.HttpStatusCode)status, status, what, ReasonText.FromBody(answer));
        }
    }
}
