using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>
/// The link cache and the pool cache share one Cache size under one lock: the pool keeps to its share, gives way
/// first when the link cache needs room, and never takes a cached link's room.
/// </summary>
public sealed class LinkCachePoolTests : IDisposable
{
    private const long M = 1024 * 1024;
    private const string Link = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private static readonly HashSet<string> NoTitles = new(StringComparer.Ordinal);

    private readonly string _location = Path.Combine(Path.GetTempPath(), "zooid-poolbudget-" + Guid.NewGuid().ToString("N"));
    private readonly FakeConfigManager _config = new();
    private readonly LinkCache _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="LinkCachePoolTests"/> class, with a 1 GB cache and half of it for the pool.
    /// </summary>
    public LinkCachePoolTests()
    {
        _config.Configuration.LinkCacheSizing = LinkCacheSizing.Fixed;
        _config.Configuration.LinkCacheSizeGb = 1;
        _config.Configuration.LinkCacheRetentionDays = 0;
        _config.Configuration.PoolSharePercent = 50;
        _cache = new LinkCache(_config, Path.Combine(_location, LinkCache.DefaultFolder), NullLogger<LinkCache>.Instance, () => DateTime.UtcNow);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_location))
        {
            Directory.Delete(_location, true);
        }
    }

    /// <summary>
    /// The pool sits beside the link cache's folder, and there is none with no pool share or no link cache.
    /// True: both caches use one location, and turning either off leaves no pool.
    /// False: the pool would sit apart from the budget it shares, or run with no share.
    /// </summary>
    [Fact]
    public void Pool_SitsBesideTheLinkCache_OnlyWithAShare()
    {
        Assert.Equal(Path.Combine(_location, PoolStore.FolderName), _cache.Pool()!.Root);
        Assert.Equal(512 * M, _cache.PoolLimitBytes());

        _config.Configuration.PoolSharePercent = 0;
        Assert.Null(_cache.Pool());
        Assert.Equal(0, _cache.PoolLimitBytes());

        _config.Configuration.PoolSharePercent = 50;
        _config.Configuration.LinkCacheSizing = LinkCacheSizing.Off;
        Assert.Null(_cache.Pool());
    }

    /// <summary>
    /// Room for a fill drops the pool's lowest scored file first and never a cached link, and fits both Pool share and what the link cache leaves.
    /// True: the pool swaps its weakest title out, and played links stay.
    /// False: a fill would drop a cached link or the pool's best title.
    /// </summary>
    [Fact]
    public void ReservePoolRoom_DropsTheLowestScoredPoolFileFirst()
    {
        var pool = Online();
        PutLink(600 * M);
        PutPool(pool, "1-low", 200 * M, 0.1);
        PutPool(pool, "2-high", 200 * M, 0.9);

        using (var room = _cache.ReservePoolRoom(150 * M, NoTitles))
        {
            Assert.NotNull(room);
        }

        Assert.Equal(new[] { "2-high" }, pool.List().Select(e => e.FileId));
        Assert.True(_cache.Holds(Link));
    }

    /// <summary>
    /// A pool file read in the last few minutes is not dropped to make room, even when it scores lowest.
    /// True: a viewer streaming from this holder keeps playing.
    /// False: making room could pull a file out from under a play.
    /// </summary>
    [Fact]
    public void ReservePoolRoom_PlayingFile_IsKept()
    {
        var pool = Online();
        PutLink(600 * M);
        PutPool(pool, "1-low", 200 * M, 0.1);
        PutPool(pool, "2-high", 200 * M, 0.9);
        pool.Read("1-low", DateTime.UtcNow);

        using (var room = _cache.ReservePoolRoom(150 * M, NoTitles))
        {
            Assert.NotNull(room);
        }

        Assert.Equal(new[] { "1-low" }, pool.List().Select(e => e.FileId));
    }

    /// <summary>
    /// The bytes a kept part file already holds count once, inside the file's size, so a resumed fill that fits gets its room.
    /// True: a fill that waited for Monthly data resumes when the whole file fits Pool share.
    /// False: the kept bytes would count twice, and a file that fits would be refused or push other titles out.
    /// </summary>
    [Fact]
    public void ReservePoolRoom_KeptPart_CountsItsBytesOnce()
    {
        var pool = Online();
        using (var part = File.Create(pool.PartPathFor("kept")))
        {
            part.SetLength(300 * M);
        }

        Assert.Null(_cache.ReservePoolRoom(400 * M, NoTitles));
        using var room = _cache.ReservePoolRoom(400 * M, NoTitles, alreadyHere: 300 * M);
        Assert.NotNull(room);
    }

    /// <summary>
    /// A fill that cannot fit, even with every other pool file gone, gets no room, and the title being filled is kept.
    /// True: the pool never passes its share or Cache size.
    /// False: a fill would run past the limit, or drop the files of its own title.
    /// </summary>
    [Fact]
    public void ReservePoolRoom_TooLarge_GetsNone()
    {
        var pool = Online();
        PutPool(pool, "1-mine", 100 * M, 0.1, "mine");

        Assert.Null(_cache.ReservePoolRoom(500 * M, new HashSet<string>(StringComparer.Ordinal) { "mine" }));
        Assert.Single(pool.List());
        Assert.Null(_cache.ReservePoolRoom(0, NoTitles));
    }

    /// <summary>
    /// A pool that is not set up, or whose drive is gone, gets no room.
    /// True: Storage offline never fills.
    /// False: a fill would write onto whatever disk is mounted where the pool was.
    /// </summary>
    [Fact]
    public void ReservePoolRoom_Offline_GetsNone()
    {
        Assert.Null(_cache.ReservePoolRoom(M, NoTitles));
    }

    /// <summary>
    /// Room held for a fill counts against the link cache until it is given back.
    /// True: a fill and a cached link cannot both take the same room.
    /// False: the two caches together could pass Cache size.
    /// </summary>
    [Fact]
    public void ReservedRoom_CountsUntilDisposed()
    {
        Online();
        var room = _cache.ReservePoolRoom(400 * M, NoTitles);
        Assert.NotNull(room);

        Assert.False(_cache.MakeRoom(700 * M));
        room!.Dispose();
        room.Dispose();
        Assert.True(_cache.MakeRoom(700 * M));
    }

    /// <summary>
    /// When the link cache needs room, pool files go first, lowest scored first, before any cached link.
    /// True: a played link is never dropped while the pool holds something.
    /// False: the pool would push out what this server's own viewers played.
    /// </summary>
    [Fact]
    public void MakeRoom_DropsPoolFilesBeforeCachedLinks()
    {
        var pool = Online();
        PutLink(400 * M);
        PutPool(pool, "1-high", 300 * M, 0.9);
        PutPool(pool, "2-low", 200 * M, 0.1);

        Assert.True(_cache.MakeRoom(300 * M));

        Assert.Equal(new[] { "1-high" }, pool.List().Select(e => e.FileId));
        Assert.True(_cache.Holds(Link));
    }

    /// <summary>
    /// The pool's removal order is lowest score first, then the file read longest ago.
    /// True: the weakest, least used title goes first.
    /// False: a title being watched could go before an idle one of the same score.
    /// </summary>
    [Fact]
    public void PoolRemovalOrder_ScoreThenOldestRead()
    {
        var at = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var order = LinkCache.PoolRemovalOrder(new[]
        {
            new PoolEntry { FileId = "read-late", Score = 0.5, FilledUtc = at, LastReadUtc = at.AddDays(2) },
            new PoolEntry { FileId = "best", Score = 0.9, FilledUtc = at },
            new PoolEntry { FileId = "never-read", Score = 0.5, FilledUtc = at.AddDays(1) }
        }).Select(e => e.FileId);

        Assert.Equal(new[] { "never-read", "read-late", "best" }, order);
    }

    private PoolStore Online()
    {
        _config.Configuration.PoolMarker = _cache.Pool()!.SetUp();
        var pool = _cache.Pool()!;
        Assert.True(pool.IsOnline());
        return pool;
    }

    private void PutLink(long size)
    {
        using (var file = new FileStream(_cache.PartPathFor(Link, ".mkv"), FileMode.Create, FileAccess.Write))
        {
            file.SetLength(size);
        }

        Assert.True(_cache.Complete(Link, ".mkv", size, CacheReason.Played));
    }

    private static void PutPool(PoolStore pool, string fileId, long size, double score, string? title = null)
    {
        using (var file = new FileStream(pool.PartPathFor(fileId), FileMode.Create, FileAccess.Write))
        {
            file.SetLength(size);
        }

        Assert.True(pool.Complete(new PoolEntry { FileId = fileId, TitleId = title ?? fileId, Size = size, Extension = ".mkv", FilledUtc = DateTime.UtcNow, Score = score }));
    }
}
