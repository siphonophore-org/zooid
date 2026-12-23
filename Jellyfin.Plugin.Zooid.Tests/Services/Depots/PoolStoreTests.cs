using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// The pool store must keep its own files, and read as offline rather than empty when its drive is missing.
/// </summary>
public sealed class PoolStoreTests : IDisposable
{
    private readonly string _location = Path.Combine(Path.GetTempPath(), "zooid-pool-" + Guid.NewGuid().ToString("N"));

    /// <inheritdoc />
    public void Dispose()
    {
        if (Directory.Exists(_location))
        {
            Directory.Delete(_location, true);
        }
    }

    private PoolStore Ready()
    {
        var marker = new PoolStore(_location, string.Empty, NullLogger.Instance).SetUp();
        return new PoolStore(_location, marker, NullLogger.Instance);
    }

    private static PoolEntry Entry(string id, long size) => new() { FileId = id, TitleId = "t", Size = size, Extension = ".mkv", FilledUtc = DateTime.UtcNow };

    /// <summary>
    /// With no marker in config, the pool is offline and lists nothing.
    /// True: an unset or missing drive never looks like an empty pool.
    /// False: a pulled drive would report every title dropped.
    /// </summary>
    [Fact]
    public void IsOnline_NoMarker_Offline()
    {
        Assert.False(new PoolStore(_location, string.Empty, NullLogger.Instance).IsOnline());
    }

    /// <summary>
    /// A marker that does not match, as after swapping drives, is offline.
    /// True: a different drive is never mistaken for the pool.
    /// False: a new empty drive would wipe the plan.
    /// </summary>
    [Fact]
    public void IsOnline_WrongMarker_Offline()
    {
        Ready();

        Assert.False(new PoolStore(_location, "other", NullLogger.Instance).IsOnline());
    }

    /// <summary>
    /// A completed fill is listed, found, and dropped.
    /// True: the pool holds and lets go of files.
    /// False: filled files would be lost or kept forever.
    /// </summary>
    [Fact]
    public void CompleteFindRemove()
    {
        var store = Ready();
        File.WriteAllBytes(store.PartPathFor("1-abc"), new byte[5]);

        Assert.True(store.Complete(Entry("1-abc", 5)));
        Assert.NotNull(store.PathFor("1-abc"));
        Assert.Equal(5, store.UsedBytes());
        Assert.True(store.Remove("1-abc"));
        Assert.Null(store.PathFor("1-abc"));
    }

    /// <summary>
    /// A part file of the wrong size is not taken.
    /// True: a cut short fill never enters the pool.
    /// False: a partial file could be served.
    /// </summary>
    [Fact]
    public void Complete_WrongSize_Refused()
    {
        var store = Ready();
        File.WriteAllBytes(store.PartPathFor("1-abc"), new byte[3]);

        Assert.False(store.Complete(Entry("1-abc", 5)));
    }

    /// <summary>
    /// Tidy clears strays but keeps listed files, the marker, and the index.
    /// True: leftovers from a crash are cleared safely.
    /// False: a crash would leave junk or tidy would delete real files.
    /// </summary>
    [Fact]
    public void Tidy_ClearsStraysOnly()
    {
        var store = Ready();
        File.WriteAllBytes(store.PartPathFor("1-abc"), new byte[5]);
        store.Complete(Entry("1-abc", 5));
        File.WriteAllBytes(Path.Combine(store.Root, "stray.bin"), new byte[1]);

        store.Tidy();

        Assert.False(File.Exists(Path.Combine(store.Root, "stray.bin")));
        Assert.NotNull(store.PathFor("1-abc"));
        Assert.True(store.IsOnline());
    }

    /// <summary>
    /// Tidy keeps a part file kept for Monthly data and deletes one that was not kept, and a kept part whose file is gone is forgotten.
    /// True: a fill Monthly data cut short keeps its bytes until the next month, and a crash still leaves no junk.
    /// False: every run would delete the kept bytes and download them again, or a crashed fill's part file would stay.
    /// </summary>
    [Fact]
    public void Tidy_KeepsKeptPartsOnly()
    {
        var store = Ready();
        File.WriteAllBytes(store.PartPathFor("5-kept"), new byte[3]);
        File.WriteAllBytes(store.PartPathFor("5-cut"), new byte[3]);
        store.KeepPart(new PoolPart { FileId = "5-kept", TitleId = "t", Validator = "\"v1\"" });
        store.KeepPart(new PoolPart { FileId = "5-gone", TitleId = "t", Validator = "\"v1\"" });

        store.Tidy();

        Assert.True(File.Exists(store.PartPathFor("5-kept")));
        Assert.False(File.Exists(store.PartPathFor("5-cut")));
        Assert.Equal(new[] { "5-kept" }, store.KeptParts().Select(k => k.FileId));
        Assert.Equal(3, store.PartBytes());
    }

    /// <summary>
    /// A kept part whose title this run does not fill is deleted, and a part taken whole into the pool is no longer kept.
    /// True: kept bytes wait only for a fill that picks them up.
    /// False: a part of a dropped title would sit on the disk for good.
    /// </summary>
    [Fact]
    public void KeptParts_DropWithTheirTitleAndOnComplete()
    {
        var store = Ready();
        File.WriteAllBytes(store.PartPathFor("5-a"), new byte[5]);
        File.WriteAllBytes(store.PartPathFor("5-b"), new byte[3]);
        store.KeepPart(new PoolPart { FileId = "5-a", TitleId = "t" });
        store.KeepPart(new PoolPart { FileId = "5-b", TitleId = "gone" });

        Assert.Equal(1, store.DropKeptPartsExcept(new HashSet<string>(StringComparer.Ordinal) { "t" }));
        Assert.False(File.Exists(store.PartPathFor("5-b")));
        Assert.True(store.Complete(Entry("5-a", 5)));
        Assert.Empty(store.KeptParts());
    }

    /// <summary>
    /// Dropping a title drops every file of it and no other.
    /// True: a title leaves the pool whole.
    /// False: half a series would stay, or another title would go with it.
    /// </summary>
    [Fact]
    public void RemoveTitle_DropsOnlyThatTitlesFiles()
    {
        var store = Ready();
        Fill(store, E("1-a", 1, "show"));
        Fill(store, E("2-b", 2, "show"));
        Fill(store, E("3-c", 3, "film"));

        Assert.Equal(2, store.RemoveTitle("show"));
        Assert.Equal(new[] { "3-c" }, store.List().Select(e => e.FileId));
    }

    /// <summary>
    /// A plan's score and reason are kept on each file of a title it names, and others keep what they had.
    /// True: what goes first when room is needed follows the last plan.
    /// False: removal order would use stale scores, or wipe the scores of titles the plan did not name.
    /// </summary>
    [Fact]
    public void Rate_SetsScoreAndReasonByTitle()
    {
        var store = Ready();
        Fill(store, E("1-a", 1, "a", 0.2));
        Fill(store, E("2-b", 2, "b", 0.7));

        store.Rate(new Dictionary<string, (double, PoolReason)> { ["a"] = (0.9, PoolReason.Watching) });

        var byId = store.List().ToDictionary(e => e.TitleId);
        Assert.Equal((0.9, PoolReason.Watching), (byId["a"].Score, byId["a"].Reason));
        Assert.Equal(0.7, byId["b"].Score);
    }

    /// <summary>
    /// A swap time is kept in the index for its kind, and reads null before any swap and while offline.
    /// True: a depot waits a day between films and a month between series across restarts.
    /// False: a restart would allow a swap every run.
    /// </summary>
    [Fact]
    public void NoteSwap_KeepsEachKindsTime()
    {
        var store = Ready();
        var at = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.Equal((null, null), store.SwapTimes());
        store.NoteSwap(series: false, at);
        store.NoteSwap(series: true, at.AddDays(1));

        Assert.Equal(((DateTime?)at, (DateTime?)at.AddDays(1)), new PoolStore(_location, File.ReadAllText(Path.Combine(store.Root, PoolStore.MarkerFile)), NullLogger.Instance).SwapTimes());
        Assert.Equal((null, null), new PoolStore(_location, "other", NullLogger.Instance).SwapTimes());
    }

    /// <summary>
    /// Part files count toward what the pool holds, and whole files do not count twice.
    /// True: a fill in progress takes its room from the budget before it is whole.
    /// False: a fill and a cached link could both take the same room.
    /// </summary>
    [Fact]
    public void PartBytes_CountsOnlyPartFiles()
    {
        var store = Ready();
        Fill(store, Entry("1-a", 4));
        File.WriteAllBytes(store.PartPathFor("2-b"), new byte[7]);

        Assert.Equal(7, store.PartBytes());
        Assert.Equal(0, new PoolStore(Path.Combine(_location, "nowhere"), string.Empty, NullLogger.Instance).PartBytes());
    }

    /// <summary>
    /// Wiping removes the pool's folder, marker and all, and leaves the rest of the location alone.
    /// True: a pool turned off or moved leaves nothing behind, and the next set up is a new pool.
    /// False: an old pool would linger on the disk, or files beside it would be lost.
    /// </summary>
    [Fact]
    public void WipeFolder_RemovesOnlyThePoolsFolder()
    {
        var store = Ready();
        Fill(store, Entry("1-a", 4));
        var beside = Path.Combine(_location, "keep.txt");
        File.WriteAllText(beside, "x");

        PoolStore.WipeFolder(_location);
        PoolStore.WipeFolder(Path.Combine(_location, "nowhere"));

        Assert.False(Directory.Exists(store.Root));
        Assert.True(File.Exists(beside));
        Assert.False(store.IsOnline());
    }

    /// <summary>
    /// A save from the page keeps the stored marker, and a pool turned off, left without a link cache, or moved loses it and is named for emptying.
    /// True: the page can never change the marker, and a pool that left its location sets up afresh.
    /// False: a save could blank the marker and read a healthy pool as Storage offline, or an old pool would linger.
    /// </summary>
    [Theory]
    [InlineData(50, "Fixed", "/a", "kept", null)]
    [InlineData(0, "Fixed", "/a", "", "/a")]
    [InlineData(50, "Off", "/a", "", "/a")]
    [InlineData(50, "Fixed", "/b", "", "/a")]
    public void SettleOnSave_KeepsOrDropsTheMarker(int share, string sizing, string after, string marker, string? wiped)
    {
        var stored = new Jellyfin.Plugin.Zooid.Configuration.PluginConfiguration { PoolSharePercent = 50, LinkCacheSizing = Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration.LinkCacheSizing.Fixed, LinkCacheSizeGb = 1, PoolMarker = "kept" };
        var incoming = new Jellyfin.Plugin.Zooid.Configuration.PluginConfiguration { PoolSharePercent = share, LinkCacheSizing = Enum.Parse<Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration.LinkCacheSizing>(sizing), LinkCacheSizeGb = 1, PoolMarker = "from-the-page" };

        var result = PoolStore.SettleOnSave(incoming, stored, "/a", after);

        Assert.Equal(wiped, result);
        Assert.Equal(marker, incoming.PoolMarker);
        Assert.Null(PoolStore.SettleOnSave(new Jellyfin.Plugin.Zooid.Configuration.PluginConfiguration(), new Jellyfin.Plugin.Zooid.Configuration.PluginConfiguration(), "/a", "/b"));
    }

    private static PoolEntry E(string id, long size, string title, double score = 0)
    {
        var entry = Entry(id, size);
        entry.TitleId = title;
        entry.Score = score;
        return entry;
    }

    private static void Fill(PoolStore store, PoolEntry entry)
    {
        File.WriteAllBytes(store.PartPathFor(entry.FileId), new byte[entry.Size]);
        Assert.True(store.Complete(entry));
    }

    /// <summary>
    /// A read counts at once, but the index is written at most every five minutes, and any other change writes it too.
    /// True: a file in play is never dropped for room, and a player's many range requests write one file every few minutes.
    /// False: every range request rewrites the index, or a playing file reads as idle and is dropped.
    /// </summary>
    [Fact]
    public void Read_CountsAtOnce_AndIsWrittenNowAndThen()
    {
        var store = Ready();
        Fill(store, Entry("1-a", 4));
        var other = Second(store);
        var at = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var soon = at + PoolStore.ReadWriteEvery - TimeSpan.FromSeconds(1);
        var later = at + PoolStore.ReadWriteEvery;

        store.Read("1-a", at);
        store.Read("1-a", soon);

        Assert.Equal(soon, Assert.Single(store.List()).LastReadUtc);
        Assert.Equal(at, Assert.Single(other.List()).LastReadUtc);
        store.Read("1-a", later);
        Assert.Equal(later, Assert.Single(other.List()).LastReadUtc);
        store.Read("1-a", later.AddSeconds(1));
        store.NoteSwap(series: false, later);
        Assert.Equal(later.AddSeconds(1), Assert.Single(other.List()).LastReadUtc);
    }

    /// <summary>
    /// A change made to the index by another store is seen, and an index that goes with its folder is not remembered.
    /// True: the pool always lists what its drive holds.
    /// False: a pool wiped or changed elsewhere would go on listing files it does not have.
    /// </summary>
    [Fact]
    public void List_IndexChangedElsewhere_IsReadAgain()
    {
        var store = Ready();
        var other = Second(store);
        Assert.Empty(other.List());

        Fill(store, Entry("1-a", 4));
        var seen = other.List().Count;
        var marker = File.ReadAllText(Path.Combine(store.Root, PoolStore.MarkerFile));
        PoolStore.WipeFolder(_location);
        Directory.CreateDirectory(store.Root);
        File.WriteAllText(Path.Combine(store.Root, PoolStore.MarkerFile), marker);

        Assert.Equal(1, seen);
        Assert.Empty(store.List());
        Assert.Null(store.PathFor("1-a"));
    }

    private PoolStore Second(PoolStore store)
        => new(_location, File.ReadAllText(Path.Combine(store.Root, PoolStore.MarkerFile)), NullLogger.Instance);
}
