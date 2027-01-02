using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Models.History;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.History;

/// <summary>
/// Reads and writes what this server's users have done with its files.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class UserHistory
{
    private readonly IUserDataManager _userData;
    private readonly HistoryStore _store;
    private readonly ApplyGuard _guard;
    private readonly ILinkRegistry _links;
    private readonly IPluginConfigurationManager _config;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserHistory"/> class.
    /// </summary>
    /// <param name="userData">Holds each user's state for each file.</param>
    /// <param name="store">Records when a state changed.</param>
    /// <param name="guard">Marks a write as one that came from a connection.</param>
    /// <param name="links">Names the file a link stands in for.</param>
    /// <param name="config">Says whether favorites are synced.</param>
    public UserHistory(IUserDataManager userData, HistoryStore store, ApplyGuard guard, ILinkRegistry links, IPluginConfigurationManager config)
    {
        ArgumentNullException.ThrowIfNull(userData);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(config);
        _userData = userData;
        _store = store;
        _guard = guard;
        _links = links;
        _config = config;
    }

    /// <summary>
    /// Names a user's state for a file to the guard.
    /// </summary>
    /// <param name="userId">The user.</param>
    /// <param name="itemId">The file.</param>
    /// <returns>The guard key.</returns>
    public static string GuardKey(Guid userId, Guid itemId) => $"History:{userId:N}/{itemId:N}";

    /// <summary>
    /// Reads a user's state for a file.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="item">The file.</param>
    /// <returns>The state, untouched when the user never opened the file.</returns>
    public HistoryState Read(User user, BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(item);
        return StateOf(_userData.GetUserData(user, item));
    }

    /// <summary>
    /// Keeps the files a user has touched, reading them all at once.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="files">The files.</param>
    /// <returns>The touched files.</returns>
    public IReadOnlyList<BaseItem> Touched(User user, IReadOnlyList<BaseItem> files)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(files);
        var data = files.Count == 0 ? new Dictionary<Guid, UserItemData>() : _userData.GetUserDataBatch(files, user);
        return files.Where(f => !HistoryMerge.IsUntouched(StateOf(data.GetValueOrDefault(f.Id)))).ToList();
    }

    private HistoryState StateOf(UserItemData? data)
    {
        bool? favorite = _config.Configuration.HistorySyncFavorites ? data?.IsFavorite ?? false : null;
        return data is null
            ? HistoryState.Untouched with { Favorite = favorite }
            : new HistoryState(data.Played, data.PlayCount, data.PlaybackPositionTicks, data.LastPlayedDate is { } played ? UtcTime.AsUtc(played) : null, favorite);
    }

    /// <summary>
    /// Reads a user's state for a file with its path and the time it changed.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="item">The file.</param>
    /// <returns>The entry.</returns>
    public HistoryEntry Entry(User user, BaseItem item)
    {
        var state = Read(user, item);
        return new HistoryEntry { ItemId = item.Id.ToString("N"), Path = PathOf(item), State = state, ChangedAt = _store.ChangedAt(user.Id, item.Id) };
    }

    /// <summary>
    /// Writes a state that came from a connection, and records it under the time it came about.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="item">The file.</param>
    /// <param name="state">The state. A null favorite mark leaves the one here.</param>
    /// <param name="changedAt">When the state came about, in this server's clock, or null for now.</param>
    /// <param name="origin">The entry key of the connection it came from.</param>
    /// <returns><c>false</c> when Jellyfin keeps no state for the file.</returns>
    public bool Write(User user, BaseItem item, HistoryState state, DateTime? changedAt, string origin)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(state);
        if (_userData.GetUserData(user, item) is not { } data)
        {
            return false;
        }

        data.Played = state.Played;
        data.PlayCount = state.PlayCount;
        data.PlaybackPositionTicks = state.PositionTicks;
        data.LastPlayedDate = state.LastPlayed;
        if (state.Favorite is { } favorite && _config.Configuration.HistorySyncFavorites)
        {
            data.IsFavorite = favorite;
        }

        using (_guard.Enter(GuardKey(user.Id, item.Id)))
        {
            _userData.SaveUserData(user, item, data, UserDataSaveReason.Import, CancellationToken.None);
        }

        var now = DateTime.UtcNow;
        _store.Record(user.Id, item.Id, changedAt is { } at && at < now ? at : now, origin);
        return true;
    }

    /// <summary>
    /// Gets a file's path, with a link or converted copy given as the file it stands in for.
    /// </summary>
    /// <param name="item">The file.</param>
    /// <returns>The path.</returns>
    public string PathOf(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var path = item.Path ?? string.Empty;
        return _links.CopiedPathFor(path) ?? path;
    }
}
