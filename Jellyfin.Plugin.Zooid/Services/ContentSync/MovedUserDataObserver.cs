using System;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Database;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Puts each user's watch state back on a file whose title folder moved, once Jellyfin lists it at its new path.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class MovedUserDataObserver : IHostedService
{
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;
    private readonly MovedUserDataStore _moved;
    private readonly ILogger<MovedUserDataObserver> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MovedUserDataObserver"/> class.
    /// </summary>
    /// <param name="library">Raises an event when an item is added.</param>
    /// <param name="users">Finds each user.</param>
    /// <param name="userData">Writes the watch state.</param>
    /// <param name="moved">Holds the state of moved files.</param>
    /// <param name="logger">Writes log entries.</param>
    public MovedUserDataObserver(ILibraryManager library, IUserManager users, IUserDataManager userData, MovedUserDataStore moved, ILogger<MovedUserDataObserver> logger)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(userData);
        ArgumentNullException.ThrowIfNull(moved);
        ArgumentNullException.ThrowIfNull(logger);
        _library = library;
        _users = users;
        _userData = userData;
        _moved = moved;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded += OnItemAdded;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _library.ItemAdded -= OnItemAdded;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Puts back the watch state waiting for an item's file.
    /// </summary>
    /// <param name="item">The item Jellyfin added.</param>
    /// <returns>How many users' state was put back.</returns>
    public int Restore(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (item.IsFolder || string.IsNullOrEmpty(item.Path))
        {
            return 0;
        }

        var restored = 0;
        foreach (var kept in _moved.Take(item.Path))
        {
            if (_users.GetUserById(kept.UserId) is not { } user || _userData.GetUserData(user, item) is not { } data)
            {
                continue;
            }

            data.Played = kept.Played;
            data.PlaybackPositionTicks = kept.PositionTicks;
            data.PlayCount = kept.PlayCount;
            data.LastPlayedDate = kept.LastPlayed;
            data.IsFavorite = kept.Favorite;
            _userData.SaveUserData(user, item, data, UserDataSaveReason.Import, CancellationToken.None);
            restored++;
        }

        return restored;
    }

    private void OnItemAdded(object? sender, ItemChangeEventArgs e)
    {
        try
        {
            if (e?.Item is { } item)
            {
                Restore(item);
            }
        }
        // A Jellyfin event handler must never throw into the change that raised it.
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not put back the watch state of a moved file");
        }
    }
}
