using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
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
    /// Gets the rule for what the calling connection may read, which allows nothing for a request no connection signed.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns>Whether the caller may read an item.</returns>
    public static Func<MediaBrowser.Controller.Entities.BaseItem, bool> ReadRule(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Entry(context) is { } entry
            ? context.RequestServices.GetRequiredService<Services.Catalog.CatalogService>().ReadRule(entry)
            : _ => false;
    }

    /// <summary>
    /// Gets the local user the calling connection reads and plays as: its own Plays as, else the plugin's.
    /// </summary>
    /// <param name="context">The request.</param>
    /// <returns>The user's ID, or null when none is set.</returns>
    public static Guid? PlaysAs(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.RequestServices.GetRequiredService<Services.Catalog.CatalogService>().PlaysAsId(Entry(context));
    }
}
