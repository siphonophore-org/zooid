using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Models.Catalog;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Catalog;

/// <summary>
/// Answers a connection's catalog questions from this server's library, only for the libraries offered to it, as its Plays as user sees them.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class CatalogService
{
    private readonly ILibraryManager _library;
    private readonly IDtoService _dtos;
    private readonly IUserManager _users;
    private readonly IPluginConfigurationManager _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="CatalogService"/> class.
    /// </summary>
    /// <param name="library">Reads items.</param>
    /// <param name="dtos">Turns items into what Jellyfin's own API returns.</param>
    /// <param name="users">Finds the Plays as user.</param>
    /// <param name="config">Reads what each connection is offered.</param>
    public CatalogService(ILibraryManager library, IDtoService dtos, IUserManager users, IPluginConfigurationManager config)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(dtos);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(config);
        _library = library;
        _dtos = dtos;
        _users = users;
        _config = config;
    }

    /// <summary>
    /// Lists the libraries offered to a connection.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <returns>The offered libraries, with their folders on this server.</returns>
    public IReadOnlyList<VirtualFolderInfo> Libraries(SourceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var offered = Offered(server);
        return _library.GetVirtualFolders().Where(f => Guid.TryParse(f.ItemId, out var id) && offered.Contains(id)).ToList();
    }

    /// <summary>
    /// Reads one page of items for a connection.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="query">The question.</param>
    /// <returns>The page, or an empty page when the folder asked for is not offered.</returns>
    public QueryResult<BaseItemDto> Items(SourceServer server, CatalogQuery query)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(query);
        var offered = Offered(server);
        if (!string.IsNullOrWhiteSpace(query.PersonName))
        {
            var person = offered.Count == 0 ? null : _library.GetPerson(query.PersonName);
            var found = person is null ? Array.Empty<BaseItemDto>() : new[] { _dtos.GetBaseItemDto(person, Options(query), PlaysAs(server)) };
            return new QueryResult<BaseItemDto>(0, found.Length, found);
        }

        // People, collections, and playlists belong to no library, so a connection with any library offered may list them.
        var peopleOnly = query.IncludeItemTypes.Count > 0 && query.IncludeItemTypes.All(t => OutsideLibraries.Any(k => string.Equals(t, k, StringComparison.OrdinalIgnoreCase)));
        var listFolder = query.ParentId is { } box ? _library.GetItemById(box) as Folder : null;
        var inCollection = listFolder is MediaBrowser.Controller.Entities.Movies.BoxSet or MediaBrowser.Controller.Playlists.Playlist;
        if (offered.Count == 0 || (query.ParentId is { } parent && !inCollection && !Inside(parent, offered)))
        {
            return new QueryResult<BaseItemDto>(query.StartIndex, 0, Array.Empty<BaseItemDto>());
        }

        var user = PlaysAs(server);

        // A collection or playlist links items from anywhere, so only those in offered libraries come back.
        if (inCollection)
        {
            return Members(listFolder!, query, offered, user);
        }
        var internalQuery = new InternalItemsQuery(user)
        {
            Recursive = query.Recursive || query.ParentId is null,
            StartIndex = Math.Max(0, query.StartIndex),
            Limit = Math.Clamp(query.Limit, 1, CatalogQuery.MaxLimit),
            SearchTerm = string.IsNullOrWhiteSpace(query.SearchTerm) ? null : query.SearchTerm,
            MinDateLastSaved = query.MinDateLastSaved,
            IncludeItemTypes = query.IncludeItemTypes.Select(t => Enum.TryParse<BaseItemKind>(t, true, out var kind) ? (BaseItemKind?)kind : null).OfType<BaseItemKind>().ToArray(),
            OrderBy = query.SortBy.Select(s => Enum.TryParse<ItemSortBy>(s, true, out var by) ? (ItemSortBy?)by : null).OfType<ItemSortBy>()
                .Select(by => (by, query.Descending ? Jellyfin.Database.Implementations.Enums.SortOrder.Descending : Jellyfin.Database.Implementations.Enums.SortOrder.Ascending)).ToList(),
            DtoOptions = Options(query),
        };

        if (query.ParentId is { } within)
        {
            internalQuery.ParentId = within;
        }
        else if (!peopleOnly)
        {
            internalQuery.TopParentIds = TopParents(offered);
        }

        if (query.Ids.Count > 0)
        {
            internalQuery.ItemIds = query.Ids.Take(CatalogQuery.MaxLimit).ToArray();
        }

        IReadOnlyList<BaseItem> items;
        int total;
        if (query.Paths.Count > 0)
        {
            items = query.Paths.Take(CatalogQuery.MaxLimit)
                .Select(p => _library.FindByPath(p, null))
                .OfType<BaseItem>()
                .Where(i => Inside(i.Id, offered))
                .ToList();
            total = items.Count;
        }
        else
        {
            var result = _library.GetItemsResult(internalQuery);
            items = result.Items;
            total = result.TotalRecordCount;
        }

        var dtos = _dtos.GetBaseItemDtos(items, internalQuery.DtoOptions, user);
        return new QueryResult<BaseItemDto>(internalQuery.StartIndex, total, dtos);
    }

    /// <summary>
    /// Gets the local user a connection's reads and plays show under.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <returns>The user, or null when none is set, which reads everything offered.</returns>
    public User? PlaysAs(SourceServer server)
        => PlaysAsId(server) is { } userId ? _users.GetUserById(userId) : null;

    /// <summary>
    /// Gets the local user a connection's reads and plays show under, and whether reads may go on at all.
    /// A Plays as user that is set but gone allows nothing, so a deleted user never opens the offered libraries to the caller.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="user">The user, or null when none is set.</param>
    /// <returns><c>false</c> when a Plays as user is set but no longer exists.</returns>
    public bool TryViewer(SourceServer server, out User? user)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (PlaysAsId(server) is not { } userId)
        {
            user = null;
            return true;
        }

        user = _users.GetUserById(userId);
        return user is not null;
    }

    /// <summary>
    /// Gets the ID of the local user a connection's reads and plays show under, whether or not that user still exists.
    /// </summary>
    /// <param name="server">The connection's entry, or null to read the plugin's own Plays as.</param>
    /// <returns>The user's ID, or null when none is set.</returns>
    public Guid? PlaysAsId(SourceServer? server)
    {
        var id = server is { PlaysAsUserId.Length: > 0 } ? server.PlaysAsUserId : _config.Configuration.PlaysAsUserId;
        return Guid.TryParse(id, out var userId) && userId != Guid.Empty ? userId : null;
    }

    /// <summary>
    /// Checks whether an item sits inside a library offered to a connection.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <param name="itemId">The item.</param>
    /// <returns><c>true</c> when the item is in an offered library.</returns>
    public bool IsOffered(SourceServer server, Guid itemId)
    {
        ArgumentNullException.ThrowIfNull(server);
        return Inside(itemId, Offered(server));
    }

    /// <summary>
    /// Builds the rule for what a connection may read: an item in a library offered to it, that its Plays as user, when one
    /// is set, may see. A Plays as user that is gone may see nothing. Build it once per request and use it for every item.
    /// </summary>
    /// <param name="server">The connection's entry.</param>
    /// <returns>Whether the connection may read an item.</returns>
    public Func<BaseItem, bool> ReadRule(SourceServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        var offered = Offered(server);
        if (PlaysAsId(server) is not { } userId)
        {
            return item => item is not null && InsideItem(item, offered);
        }

        var user = _users.GetUserById(userId);
        return item => user is not null && item is not null && InsideItem(item, offered) && item.IsVisible(user);
    }

    private static readonly string[] OutsideLibraries = { nameof(BaseItemKind.Person), nameof(BaseItemKind.BoxSet), nameof(BaseItemKind.Playlist) };

    private QueryResult<BaseItemDto> Members(Folder folder, CatalogQuery query, HashSet<Guid> offered, User? user)
    {
        var kinds = query.IncludeItemTypes.Select(t => Enum.TryParse<BaseItemKind>(t, true, out var kind) ? (BaseItemKind?)kind : null).OfType<BaseItemKind>().ToHashSet();
        var members = folder.GetLinkedChildren()
            .Where(i => i is not null && (kinds.Count == 0 || kinds.Contains(i.GetBaseItemKind())))
            .Where(i => user is null || i.IsVisible(user))
            .Where(i => Inside(i.Id, offered))
            .DistinctBy(i => i.Id)
            .ToList();
        var start = Math.Max(0, query.StartIndex);
        var page = members.Skip(start).Take(Math.Clamp(query.Limit, 1, CatalogQuery.MaxLimit)).ToList();
        var dtos = _dtos.GetBaseItemDtos(page, Options(query), user);
        return new QueryResult<BaseItemDto>(start, members.Count, dtos);
    }

    // Jellyfin keys an item's top parent by the library's folders on disk, not by the library itself.
    private Guid[] TopParents(HashSet<Guid> offered) => offered
        .SelectMany(id => _library.GetItemById(id) is CollectionFolder folder && folder.PhysicalFolderIds.Length > 0 ? folder.PhysicalFolderIds : new[] { id })
        .Distinct()
        .ToArray();

    private static HashSet<Guid> Offered(SourceServer server) =>
        server.OfferedLibraryIds.Select(id => Guid.TryParse(id, out var guid) ? guid : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();

    private bool Inside(Guid itemId, HashSet<Guid> offered)
    {
        if (offered.Contains(itemId))
        {
            return true;
        }

        var item = _library.GetItemById(itemId);
        return item is not null && InsideItem(item, offered);
    }

    private bool InsideItem(BaseItem item, HashSet<Guid> offered)
        => offered.Contains(item.Id) || _library.GetCollectionFolders(item).Any(f => offered.Contains(f.Id));

    private static DtoOptions Options(CatalogQuery query)
    {
        var fields = query.Fields.Select(f => Enum.TryParse<ItemFields>(f, true, out var field) ? (ItemFields?)field : null).OfType<ItemFields>().ToArray();
        return new DtoOptions(false)
        {
            Fields = fields,
            EnableImages = query.EnableImages,
            EnableUserData = false,
        };
    }
}
