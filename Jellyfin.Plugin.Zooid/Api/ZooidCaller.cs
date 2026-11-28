using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Connections;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Api;

/// <summary>
/// Tells a signed route which connection called it, and which local user that connection reads and plays as.
/// </summary>
public static class ZooidCaller
{
    /// <summary>
    /// Gets the calling connection's server entry.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns>The entry, or null when the request was not signed by a connection.</returns>
    public static SourceServer? Entry(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var connection = ZooidSignedFilter.ConnectionOf(context);
        return connection is null ? null : context.RequestServices.GetRequiredService<ConnectionBook>().Find(connection.ServerId);
    }

    /// <summary>
    /// Gets the local user the calling connection reads and plays as: its own Plays as, else the plugin's.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns>The user's ID, or null when none is set.</returns>
    public static Guid? PlaysAs(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entry = Entry(context);
        var config = context.RequestServices.GetRequiredService<IPluginConfigurationManager>().Configuration;
        var id = entry is { PlaysAsUserId.Length: > 0 } ? entry.PlaysAsUserId : config.PlaysAsUserId;
        return Guid.TryParse(id, out var user) ? user : null;
    }
}
