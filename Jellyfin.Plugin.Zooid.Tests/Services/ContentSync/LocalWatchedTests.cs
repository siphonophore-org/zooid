using System;
using System.Collections.Generic;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// The watched filter reads this server's own users: it applies only to users that exist here, and hides a file only when every one of them played this server's copy or link of it.
/// </summary>
public sealed class LocalWatchedTests
{
    private const string Copy = "/local/movies/Film.mkv";
    private readonly User _ann = new("ann", "Default", "Default");
    private readonly User _ben = new("ben", "Default", "Default");
    private readonly Dictionary<string, BaseItem> _items = new(StringComparer.Ordinal);
    private readonly HashSet<Guid> _played = new();
    private readonly ILibraryManager _library;
    private readonly IUserManager _users;
    private readonly IUserDataManager _userData;

    /// <summary>
    /// Initializes a new instance of the <see cref="LocalWatchedTests"/> class, with two local users and a library that finds items by path.
    /// </summary>
    public LocalWatchedTests()
    {
        var (library, libraryStub) = InterfaceStub.Create<ILibraryManager>();
        libraryStub.Answer(nameof(ILibraryManager.FindByPath), args => _items.TryGetValue((string)args[0]!, out var item) ? item : null);
        var (users, usersStub) = InterfaceStub.Create<IUserManager>();
        usersStub.Answer(nameof(IUserManager.GetUserById), args => args[0] is Guid id ? (id == _ann.Id ? _ann : id == _ben.Id ? _ben : null) : null);
        var (userData, userDataStub) = InterfaceStub.Create<IUserDataManager>();
        userDataStub.Answer(nameof(IUserDataManager.GetUserData), args => new UserItemData { Key = "k", Played = _played.Contains(((User)args[0]!).Id) });
        (_library, _users, _userData) = (library, users, userData);
    }

    /// <summary>
    /// The filter applies to the picked users that exist here, and not at all when it is off, nothing is picked, or an ID is not one.
    /// True: a user removed from this server no longer holds a file back, and a typo never widens the filter.
    /// False: the filter would wait on a user that is gone, or drop one picked user and hide files from the rest.
    /// </summary>
    [Fact]
    public void FilterUsers_PickedUsers_AreThoseThatExistHere()
    {
        var gone = Guid.NewGuid().ToString("N");

        Assert.Equal(new[] { _ann.Id }, LocalWatched.FilterUsers(true, new[] { _ann.Id.ToString("N"), gone }, _users));
        Assert.Null(LocalWatched.FilterUsers(false, new[] { _ann.Id.ToString("N") }, _users));
        Assert.Null(LocalWatched.FilterUsers(true, Array.Empty<string>(), _users));
        Assert.Null(LocalWatched.FilterUsers(true, new[] { gone }, _users));
        Assert.Null(LocalWatched.FilterUsers(true, new[] { _ann.Id.ToString("N"), "not-an-id" }, _users));
        Assert.Null(LocalWatched.FilterUsers(true, new[] { _ann.Id.ToString("N") }, null));
    }

    /// <summary>
    /// A file counts as watched only when every picked user played this server's copy, or the link that stands for it.
    /// True: a film everyone here has seen is not copied again, and one someone has not seen is.
    /// False: a film one user has not seen would be held back, or a file with no copy here would never sync.
    /// </summary>
    [Theory]
    [InlineData("copy", true, true, true)]
    [InlineData("copy", true, false, false)]
    [InlineData("link", true, true, true)]
    [InlineData("none", true, true, false)]
    public void ByAll_EveryUserPlayedTheLocalItem_IsWatched(string held, bool annPlayed, bool benPlayed, bool expected)
    {
        if (held == "copy")
        {
            _items[Copy] = new Movie { Id = Guid.NewGuid(), Path = Copy };
        }
        else if (held == "link")
        {
            _items["/local/movies/Film.strm"] = new Movie { Id = Guid.NewGuid(), Path = "/local/movies/Film.strm" };
        }

        if (annPlayed)
        {
            _played.Add(_ann.Id);
        }

        if (benPlayed)
        {
            _played.Add(_ben.Id);
        }

        var watched = LocalWatched.ByAll(Copy, new[] { _ann.Id, _ben.Id }, _library, _users, _userData);

        Assert.Equal(expected, watched);
    }

    /// <summary>
    /// With no users, no path, or a missing service, nothing counts as watched.
    /// True: a filter that cannot be checked never hides a file.
    /// False: a missing service would hide every file.
    /// </summary>
    [Fact]
    public void ByAll_NothingToCheck_IsNotWatched()
    {
        _items[Copy] = new Movie { Id = Guid.NewGuid(), Path = Copy };
        _played.Add(_ann.Id);

        Assert.False(LocalWatched.ByAll(Copy, null, _library, _users, _userData));
        Assert.False(LocalWatched.ByAll(null, new[] { _ann.Id }, _library, _users, _userData));
        Assert.False(LocalWatched.ByAll(Copy, new[] { _ann.Id }, null, _users, _userData));
        Assert.False(LocalWatched.ByAll(Copy, new[] { Guid.NewGuid() }, _library, _users, _userData));
    }
}
