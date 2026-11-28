using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Links;
using MediaBrowser.Controller.Library;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Answers the watched filter from this server's own users: whether every picked local user has played the local copy or link of a file.
/// </summary>
public static class LocalWatched
{
    /// <summary>
    /// Picks the configured watched filter users that exist on this server.
    /// </summary>
    /// <param name="enabled">Whether the watched filter is on.</param>
    /// <param name="userIds">The configured user IDs.</param>
    /// <param name="users">Finds local users, or null when none can be read.</param>
    /// <returns>The users, or null when the filter does not apply, as when it is off, an ID is invalid, or none of the users exist here.</returns>
    public static IReadOnlyList<Guid>? FilterUsers(bool enabled, IReadOnlyCollection<string>? userIds, IUserManager? users)
    {
        if (!enabled || userIds is not { Count: > 0 } || users is null)
        {
            return null;
        }

        var picked = new List<Guid>(userIds.Count);
        foreach (var raw in userIds)
        {
            // Dropping one user would widen the filter, so an invalid ID turns it off.
            if (!Guid.TryParse(raw, CultureInfo.InvariantCulture, out var id))
            {
                return null;
            }

            if (users.GetUserById(id) is not null)
            {
                picked.Add(id);
            }
        }

        return picked.Count == 0 ? null : picked.Distinct().ToList();
    }

    /// <summary>
    /// Says whether every user has played this server's item at a path, or at the link that stands for it.
    /// </summary>
    /// <param name="localPath">Where the file is or would be on this server.</param>
    /// <param name="userIds">The users that must all have played it.</param>
    /// <param name="library">Finds the local item.</param>
    /// <param name="users">Finds the local users.</param>
    /// <param name="userData">Reads each user's played state.</param>
    /// <returns><c>true</c> only when a local item exists and every user has played it.</returns>
    public static bool ByAll(string? localPath, IReadOnlyList<Guid>? userIds, ILibraryManager? library, IUserManager? users, IUserDataManager? userData)
    {
        if (string.IsNullOrEmpty(localPath) || userIds is not { Count: > 0 } || library is null || users is null || userData is null)
        {
            return false;
        }

        var item = library.FindByPath(localPath, false)
            ?? (LinkPaths.LinkPathFor(localPath) is { } link ? library.FindByPath(link, false) : null);
        if (item is null)
        {
            return false;
        }

        foreach (var id in userIds)
        {
            var user = users.GetUserById(id);
            if (user is null || userData.GetUserData(user, item)?.Played != true)
            {
                return false;
            }
        }

        return true;
    }
}
