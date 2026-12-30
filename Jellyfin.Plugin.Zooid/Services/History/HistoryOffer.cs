using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.Catalog;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.History;

/// <summary>
/// Answers connections about the users this server offers them for history. A connection learns of no other user, and reads and changes only files in the libraries offered to it, while this server's Direction for it is Sync.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class HistoryOffer
{
    private readonly IPluginConfigurationManager _config;
    private readonly IUserManager _users;
    private readonly ILibraryManager _library;
    private readonly ILocalItems _localItems;
    private readonly CatalogService _catalog;
    private readonly UserHistory _history;
    private readonly HistoryStore _store;
    private readonly object _gate = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="HistoryOffer"/> class.
    /// </summary>
    /// <param name="config">Says whether history sync is on.</param>
    /// <param name="users">Finds the offered users.</param>
    /// <param name="library">Finds files by ID.</param>
    /// <param name="localItems">Finds files and links by path.</param>
    /// <param name="catalog">Says which files a connection may read.</param>
    /// <param name="history">Reads and writes each user's state.</param>
    /// <param name="store">Lists what changed.</param>
    public HistoryOffer(IPluginConfigurationManager config, IUserManager users, ILibraryManager library, ILocalItems localItems, CatalogService catalog, UserHistory history, HistoryStore store)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(localItems);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(store);
        _config = config;
        _users = users;
        _library = library;
        _localItems = localItems;
        _catalog = catalog;
        _history = history;
        _store = store;
    }

    /// <summary>
    /// Lists the users offered to a connection.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <returns>The users by name, or none while history sync is off or the Direction is not Sync.</returns>
    public IReadOnlyList<HistoryUser> Users(SourceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        return !server.Syncs ? Array.Empty<HistoryUser>() : server.HistoryUserIds.Select(id => Offered(server, id)).OfType<User>()
            .OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase)
            .Select(u => new HistoryUser { Id = u.Id.ToString("N"), Name = u.Username })
            .ToList();
    }

    /// <summary>
    /// Reads one page of an offered user's history. While the Direction is not Sync the page is empty and says so.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="query">The question.</param>
    /// <returns>The page, or null when the user is not offered to the connection.</returns>
    public HistoryPage? Read(SourceServer server, HistoryQuery query)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(query);
        if (Offered(server, query.UserId) is not { } user)
        {
            return null;
        }

        if (!server.Syncs)
        {
            return new HistoryPage();
        }

        var may = _catalog.ReadRule(server);
        // The newest change is read first, so one that lands during the read is read again rather than missed.
        var page = new HistoryPage { LastChange = _store.LastChange(), TakesChanges = true };
        if (query.Paths is { } paths)
        {
            page.Items = paths.Take(HistoryQuery.MaxItems).Select(p => _localItems.FindByPath(p, false)).OfType<BaseItem>()
                .DistinctBy(i => i.Id).Where(may).Select(i => _history.Entry(user, i)).ToList();
        }
        else if (query.Since is { } since)
        {
            var changes = _store.ChangesSince(user.Id, since, server.Key, HistoryQuery.MaxItems);
            page.More = changes.Count == HistoryQuery.MaxItems;
            page.LastChange = page.More ? changes[^1].Number : page.LastChange;
            page.Items = changes.Select(c => _library.GetItemById(c.ItemId)).OfType<BaseItem>().Where(may).Select(i => _history.Entry(user, i)).ToList();
        }
        else
        {
            var start = Math.Max(0, query.StartIndex);
            var libraries = server.OfferedLibraryIds.Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty).Where(id => id != Guid.Empty).ToList();
            var files = _catalog.Files(libraries, start, HistoryQuery.MaxItems);
            page.NextStartIndex = files.Count == HistoryQuery.MaxItems ? start + files.Count : null;
            page.Items = _history.Touched(user, files).Where(may).Select(f => _history.Entry(user, f)).ToList();
        }

        return page;
    }

    /// <summary>
    /// Writes the states a connection proposes for an offered user. Each is written only while the file still holds the state the connection read, and none while the Direction is not Sync.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="proposals">The proposed states.</param>
    /// <returns>One answer for each proposal, or null when the user is not offered to the connection.</returns>
    public IReadOnlyList<HistoryResult>? Apply(SourceServer server, HistoryProposals proposals)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(proposals);
        if (Offered(server, proposals.UserId) is not { } user)
        {
            return null;
        }

        var may = _catalog.ReadRule(server);
        return (proposals.Items ?? new List<HistoryProposal>()).Where(p => p is not null).Take(HistoryQuery.MaxItems).Select(p => Apply(server, user, may, p)).ToList();
    }

    private HistoryResult Apply(SourceServer server, User user, Func<BaseItem, bool> may, HistoryProposal proposal)
    {
        var result = new HistoryResult { ItemId = proposal.ItemId ?? string.Empty };
        if (proposal.Expected is null || proposal.Proposed is not { PlayCount: >= 0, PositionTicks: >= 0 } proposed
            || !Guid.TryParse(proposal.ItemId, out var id) || _library.GetItemById(id) is not { IsFolder: false } item || !may(item))
        {
            return result;
        }

        if (!server.Syncs)
        {
            return result;
        }

        lock (_gate)
        {
            var held = _history.Read(user, item);
            if (HistoryMerge.Same(held, proposed))
            {
                result.Applied = true;
            }
            else if (!HistoryMerge.Same(held, proposal.Expected))
            {
                result.Current = _history.Entry(user, item);
            }
            else
            {
                result.Applied = _history.Write(user, item, proposed, proposal.ChangedAt, server.Key);
            }
        }

        return result;
    }

    private User? Offered(SourceServer server, string? userId)
        => _config.Configuration.EnableHistorySync && server.IsEnabled && Guid.TryParse(userId, out var id)
            && server.HistoryUserIds.Any(o => Guid.TryParse(o, out var offered) && offered == id)
            ? _users.GetUserById(id)
            : null;
}
