using System;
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
}
