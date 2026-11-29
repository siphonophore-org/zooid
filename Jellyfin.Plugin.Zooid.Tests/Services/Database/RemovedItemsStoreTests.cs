using System;
using System.Collections.Generic;
using System.Linq;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Database;

/// <summary>
/// The removal record must name every item removed since a time, once each.
/// </summary>
public sealed class RemovedItemsStoreTests : IDisposable
{
    private static readonly DateTime Noon = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private readonly DatabaseTempFolder _folder = new("removed");
    private readonly SyncDatabase _database;
    private readonly FixedProvider _provider;
    private readonly RemovedItemsStore _store;

    /// <summary>
    /// Initializes a new instance of the <see cref="RemovedItemsStoreTests"/> class.
    /// </summary>
    public RemovedItemsStoreTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
        _provider = new FixedProvider(_database);
        _store = new RemovedItemsStore(_provider, NullLogger<RemovedItemsStore>.Instance);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    /// <summary>
    /// A removal with no item id is refused.
    /// True: the record never holds a removal that names nothing.
    /// False: a blank id would be handed to a peer as an item to remove.
    /// </summary>
    [Fact]
    public void Note_MissingId_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => _store.Note(null!, null, Noon));
        Assert.Throws<ArgumentException>(() => _store.Note(string.Empty, null, Noon));
        Assert.Empty(_store.Since(DateTime.UnixEpoch));
    }

    /// <summary>
    /// Removals at or after the asked time are returned once each, and earlier ones are not.
    /// True: a peer that asks from its last scan hears of every removal since, the one at that instant included.
    /// False: a removal on the boundary would be missed for good, or an item removed twice would be listed twice.
    /// </summary>
    [Fact]
    public void Since_RemovalsAroundTheAskedTime_ReturnsThoseAtOrAfterItOnce()
    {
        _store.Note("before", null, Noon.AddSeconds(-1));
        _store.Note("at", null, Noon);
        _store.Note("after", null, Noon.AddHours(1));
        _store.Note("after", null, Noon.AddHours(2));

        var ids = _store.Since(Noon);

        Assert.Equal(new[] { "after", "at" }, ids.OrderBy(i => i, StringComparer.Ordinal));
    }

    /// <summary>
    /// A removal noted in local time is compared in UTC.
    /// True: a server in any time zone answers the same question the same way.
    /// False: removals would be missed or repeated by the zone's offset.
    /// </summary>
    [Fact]
    public void Since_RemovalNotedInLocalTime_IsComparedInUtc()
    {
        _store.Note("local", null, Noon.ToLocalTime());

        Assert.Single(_store.Since(Noon));
        Assert.Empty(_store.Since(Noon.AddSeconds(1)));
    }

    /// <summary>
    /// A removal with no path or no origin records nothing.
    /// True: only removals that can be reported are kept.
    /// False: the log would fill with rows nobody can be told about.
    /// </summary>
    [Theory]
    [InlineData(null, "origin-id")]
    [InlineData("", "origin-id")]
    [InlineData("/local/film.mkv", null)]
    [InlineData("/local/film.mkv", "")]
    public void NoteCopy_MissingPathOrOrigin_RecordsNothing(string? path, string? origin)
    {
        _store.NoteCopy(path, origin, Noon);

        Assert.Empty(_store.CopiesSince(DateTime.UnixEpoch));
    }

    /// <summary>
    /// A copy's removal, which carries a path and an origin but no item id, is listed as a copy and never as an item.
    /// True: a peer learns whose file was removed, and gets no blank id to remove.
    /// False: a removed copy would be lost, or would reach a peer as an item with an empty id.
    /// </summary>
    [Fact]
    public void CopiesSince_RemovedCopyAndRemovedItem_ListsOnlyTheCopy()
    {
        _store.NoteCopy("/media/movies/copy.mkv", "origin-1", DateTime.UtcNow);
        _store.NoteCopy("/media/movies/own.mkv", string.Empty, DateTime.UtcNow);
        _store.Note("plain-item", null, DateTime.UtcNow);

        var copies = _store.CopiesSince(DateTime.UnixEpoch);
        var later = _store.CopiesSince(DateTime.UtcNow.AddDays(1));
        var ids = _store.Since(DateTime.UnixEpoch);

        Assert.Equal(new KeyValuePair<string, string>("/media/movies/copy.mkv", "origin-1"), Assert.Single(copies));
        Assert.Empty(later);
        Assert.Equal("plain-item", Assert.Single(ids));
    }

    /// <summary>
    /// Trimming forgets removals before the cutoff, keeps the one at it, and says how many it forgot.
    /// True: the record stays small and still answers from the cutoff on.
    /// False: the table would grow without end, or a removal still inside the window would be lost.
    /// </summary>
    [Fact]
    public void Trim_Cutoff_ForgetsOnlyOlderRemovals()
    {
        _store.Note("old-1", null, Noon.AddDays(-2));
        _store.Note("old-2", null, Noon.AddSeconds(-1));
        _store.Note("at", null, Noon);
        _store.Note("new", null, Noon.AddDays(1));

        var forgotten = _store.Trim(Noon);
        var again = _store.Trim(Noon);

        Assert.Equal(2, forgotten);
        Assert.Equal(0, again);
        Assert.Equal(new[] { "at", "new" }, _store.Since(DateTime.UnixEpoch).OrderBy(i => i, StringComparer.Ordinal));
    }

    /// <summary>
    /// An item id is stored as data, whatever it holds.
    /// True: an id is only ever a value.
    /// False: an id built into the SQL text could drop or read the table.
    /// </summary>
    [Fact]
    public void Note_IdWithSqlInIt_IsStoredAsText()
    {
        const string Hostile = "x'); DROP TABLE RemovedItems; --";

        _store.Note(Hostile, null, Noon);

        Assert.Equal(Hostile, Assert.Single(_store.Since(Noon)));
    }
}
