using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// Mapping paths must place each title folder of a split once and keep every file of it there.
/// </summary>
public sealed class MappingPathsTests : IDisposable
{
    private const long G = 1_000_000_000;

    private readonly DatabaseTempFolder _folder = new("mapping-paths");
    private readonly SyncDatabase _database;
    private readonly Dictionary<string, (long Total, long Free)> _disks = new()
    {
        ["/disk1"] = (1000 * G, 100 * G),
        ["/disk2"] = (1000 * G, 900 * G),
    };

    /// <summary>
    /// Initializes a new instance of the <see cref="MappingPathsTests"/> class.
    /// </summary>
    public MappingPathsTests()
    {
        _database = new SyncDatabase(NullLogger<SyncDatabase>.Instance, _folder.DataPath);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _database.Dispose();
        _folder.Dispose();
    }

    private MappingPaths Paths() =>
        new(new TitlePlacementStore(new FixedProvider(_database), NullLogger<TitlePlacementStore>.Instance), new FakeConfigManager(), root => _disks.TryGetValue(root, out var r) ? r : null);

    private static (SourceServer Server, LibraryMapping Mapping) Split(SplitRule rule) =>
        (new SourceServer { Key = "s" }, new LibraryMapping { SourceLibraryId = "tv", LocalLibraryId = "tv", SourceRootPath = "/src/tv", LocalRootPath = "/disk1", SplitRootPaths = new List<string> { "/disk2" }, SplitRule = rule });

    /// <summary>
    /// Without a split, the path translates as it always did.
    /// True: a one-path mapping works unchanged.
    /// False: plain mappings would break.
    /// </summary>
    [Fact]
    public void LocalPathFor_NoSplit_Translates()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/m", LocalRootPath = "/media/m" };

        Assert.Equal("/media/m/Dune/Dune.mkv", Paths().LocalPathFor(new SourceServer(), mapping, "/src/m/Dune/Dune.mkv"));
    }

    /// <summary>
    /// Balanced puts a new title on the emptier disk, and later files of it follow, even after the disks change.
    /// True: a show never splits across disks.
    /// False: episodes would scatter as free space moves.
    /// </summary>
    [Fact]
    public void LocalPathFor_Balanced_PlacesOnceAndRemembers()
    {
        var paths = Paths();
        var (server, mapping) = Split(SplitRule.Balanced);

        var first = paths.LocalPathFor(server, mapping, "/src/tv/Friends/S01/e1.mkv", G);
        _disks["/disk1"] = (1000 * G, 999 * G);
        var second = paths.LocalPathFor(server, mapping, "/src/tv/Friends/S01/e2.mkv", G);

        Assert.Equal("/disk2/Friends/S01/e1.mkv", first);
        Assert.Equal("/disk2/Friends/S01/e2.mkv", second);
    }

    /// <summary>
    /// Fill in order uses the first disk while it has room.
    /// True: the first disk fills before the second.
    /// False: the rule would act like Balanced.
    /// </summary>
    [Fact]
    public void LocalPathFor_FillInOrder_FirstWithRoom()
    {
        var (server, mapping) = Split(SplitRule.FillInOrder);

        Assert.Equal("/disk1/Dune/Dune.mkv", Paths().LocalPathFor(server, mapping, "/src/tv/Dune/Dune.mkv", G));
    }

    /// <summary>
    /// With no disk of the split having room, the title waits.
    /// True: nothing is written to a full disk.
    /// False: a download would fail midway.
    /// </summary>
    [Fact]
    public void LocalPathFor_NoRoom_Null()
    {
        var (server, mapping) = Split(SplitRule.Balanced);

        Assert.Null(Paths().LocalPathFor(server, mapping, "/src/tv/Big/b.mkv", 5000 * G));
    }

    /// <summary>
    /// A local file maps back to its source path from whichever disk it is on.
    /// True: links and removals find the file on the source.
    /// False: files on the second disk would look foreign.
    /// </summary>
    [Fact]
    public void SourcePathFor_FromEitherDisk()
    {
        var (_, mapping) = Split(SplitRule.Balanced);

        Assert.Equal("/src/tv/Friends/e1.mkv", MappingPaths.SourcePathFor(mapping, "/disk2/Friends/e1.mkv"));
        Assert.Null(MappingPaths.SourcePathFor(mapping, "/elsewhere/x.mkv"));
        Assert.True(MappingPaths.IsUnderAny(mapping, "/disk2/Friends/e1.mkv"));
        Assert.Equal(2, MappingPaths.CandidatePaths(mapping, "/src/tv/Friends/e1.mkv").Count());
    }

    /// <summary>
    /// A mapping that takes two folders on the source places a file from either under the same local path, and a local file maps back to a path under each.
    /// True: a library spread over two folders there fills one library here, and links and removals can find a file in either.
    /// False: files from the second folder would land at a wrong path or not at all.
    /// </summary>
    [Fact]
    public void TwoSourceFolders_TranslateBothWays()
    {
        var server = new SourceServer { Key = "a" };
        var mapping = new LibraryMapping { SourceRootPath = "/src/a", SourceRootPaths = new() { "/src/a", "/src/b" }, LocalRootPath = "/media/films" };

        Assert.Equal("/media/films/Film (2020)/f.mkv", Paths().LocalPathFor(server, mapping, "/src/b/Film (2020)/f.mkv"));
        Assert.Equal("/media/films/Other (2021)/o.mkv", Paths().LocalPathFor(server, mapping, "/src/a/Other (2021)/o.mkv"));
        Assert.Equal(new[] { "/src/a/Film (2020)/f.mkv", "/src/b/Film (2020)/f.mkv" }, MappingPaths.SourcePathsFor(mapping, "/media/films/Film (2020)/f.mkv"));
        Assert.Equal("/src/a/Film (2020)/f.mkv", MappingPaths.SourcePathFor(mapping, "/media/films/Film (2020)/f.mkv"));
        Assert.Empty(MappingPaths.SourcePathsFor(mapping, "/elsewhere/x.mkv"));
    }
}
