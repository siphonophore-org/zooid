using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Finds the other servers a link can stream from when the server that won its file is down, full, or
/// refuses. They are the pull servers that map the folder the link sits in, tried in rank order.
/// </summary>
public static class LinkFallback
{
    /// <summary>The route a link streams from when nothing has moved it, the server that won its file.</summary>
    /// <param name="link">The link to route.</param>
    /// <returns>The route.</returns>
    public static LinkRoute PrimaryOf(LinkEntry link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new LinkRoute(link.ServerKey ?? string.Empty, link.LinkId);
    }

    /// <summary>
    /// The route a link's playback is reported on: the one it streams from, except a holder, which has no users,
    /// so the link's own server hears of the play.
    /// </summary>
    /// <param name="link">The link played.</param>
    /// <param name="route">The route its viewer streams from, or null for the link's own server.</param>
    /// <returns>The route to report to.</returns>
    public static LinkRoute ReportedTo(LinkEntry link, LinkRoute? route)
        => route is null or HolderRoute ? PrimaryOf(link) : route;

    /// <summary>
    /// The other servers this one pulls Content from whose enabled library mappings cover the folder a link
    /// sits in, on any of a split's paths, highest ranked first, each with the path the file would have there.
    /// </summary>
    /// <param name="config">The configuration that lists the pull servers and their library mappings.</param>
    /// <param name="link">The link to find other servers for.</param>
    /// <returns>The other servers, highest ranked first.</returns>
    public static IEnumerable<LinkAlternate> Alternates(PluginConfiguration config, LinkEntry link)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(link);
        foreach (var server in config.GetPullServers().Where(s => s.Takes(Models.Queue.HintKind.Content)))
        {
            if (string.Equals(server.Key, link.ServerKey, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // A mapping that takes several folders there gives a path under each, since a copy here does not say which holds it.
            var mapping = server.GetEnabledLibraryMappings().FirstOrDefault(m => MappingPaths.SourcePathsFor(m, link.CopiedPath).Count > 0);
            if (mapping is null)
            {
                continue;
            }

            foreach (var path in MappingPaths.SourcePathsFor(mapping, link.CopiedPath))
            {
                yield return new LinkAlternate(server, path);
            }
        }
    }
}
