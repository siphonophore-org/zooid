using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Connections;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Cleanup;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.MetadataSync;
using Jellyfin.Plugin.Zooid.Services.PeopleSync;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Connections;

/// <summary>
/// Removes what a cut connection leaves behind: its sync rows, the hints owed to it and sent by it, and its links.
/// Copies are this server's files and stay.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public class ConnectionRows
{
    private readonly ContentSyncTableManager _content;
    private readonly MetadataSyncTableManager _metadata;
    private readonly PeopleSyncTableManager _people;
    private readonly OutboundHintStore _outbound;
    private readonly InboundHintStore _inbound;
    private readonly ILibraryManager _library;
    private readonly ILogger<ConnectionRows> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ConnectionRows"/> class.
    /// </summary>
    /// <param name="content">Removes Content rows and finds links.</param>
    /// <param name="metadata">Removes Metadata rows.</param>
    /// <param name="people">Removes People rows.</param>
    /// <param name="outbound">Removes the hints owed to the connection.</param>
    /// <param name="inbound">Removes the hints the connection sent.</param>
    /// <param name="library">Lists the library folders links are removed under.</param>
    /// <param name="logger">Writes what was removed.</param>
    public ConnectionRows(
        ContentSyncTableManager content,
        MetadataSyncTableManager metadata,
        PeopleSyncTableManager people,
        OutboundHintStore outbound,
        InboundHintStore inbound,
        ILibraryManager library,
        ILogger<ConnectionRows> logger)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(metadata);
        ArgumentNullException.ThrowIfNull(people);
        ArgumentNullException.ThrowIfNull(outbound);
        ArgumentNullException.ThrowIfNull(inbound);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(logger);
        _content = content;
        _metadata = metadata;
        _people = people;
        _outbound = outbound;
        _inbound = inbound;
        _library = library;
        _logger = logger;
    }

    /// <summary>
    /// Removes every row, hint, and link of a cut connection.
    /// </summary>
    /// <param name="key">The cut connection's entry key.</param>
    /// <param name="serverId">The cut connection's server ID.</param>
    /// <returns>How many rows went from each table.</returns>
    public ServerRowsRemoved Forget(string key, string serverId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentException.ThrowIfNullOrWhiteSpace(serverId);
        var links = RemoveLinks(key);
        var removed = new ServerRowsRemoved
        {
            Content = _content.DeleteByServerKey(key),
            Metadata = _metadata.DeleteByServerKey(key),
            People = _people.DeleteByServerKey(key),
            Hints = _outbound.DeleteForPeer(key) + _inbound.DeleteForOrigin(serverId)
        };
        _logger.LogInformation(
            "Forgot {ServerId}: {Content} content, {Metadata} metadata, {People} people row(s), {Hints} queued hint(s), {Links} link(s)",
            serverId, removed.Content, removed.Metadata, removed.People, removed.Hints, links);
        return removed;
    }

    private int RemoveLinks(string key)
    {
        var roots = _library.GetVirtualFolders().SelectMany(folder => folder.Locations ?? Array.Empty<string>()).ToList();
        var links = 0;
        foreach (var row in (_content.TryGetLinks() ?? new List<SyncItem>()).Where(row => string.Equals(row.ServerKey, key, StringComparison.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrEmpty(row.LocalPath) || !LinkFiles.IsOwnLink(row.LocalPath))
            {
                continue;
            }

            var root = roots.FirstOrDefault(location => row.LocalPath.StartsWith(location.TrimEnd('/', '\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
            if (root is not null && FileDeletionService.DeleteLinkWithFolders(row.LocalPath, _logger, root))
            {
                links++;
            }
        }

        return links;
    }
}
