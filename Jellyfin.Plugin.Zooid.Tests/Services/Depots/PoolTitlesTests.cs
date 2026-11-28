using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.Depots;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Depots;

/// <summary>
/// Link rows must group into whole titles keyed the same on every holder, scored by how new and how watched they are.
/// </summary>
public class PoolTitlesTests
{
    private static readonly DateTime Now = new(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc);

    private readonly PluginConfiguration _config = new()
    {
        Servers =
        {
            new SourceServer
            {
                Key = "src",
                Url = "http://source",
                Identity = new ConnectionIdentity { ServerId = "SRC", Accepted = true },
                LibraryMappings =
                {
                    new LibraryMapping { SourceLibraryId = "shows", SourceRootPath = "/media/shows" },
                    new LibraryMapping { SourceLibraryId = "films", SourceRootPath = "/media/films/" }
                }
            }
        }
    };

    private static SyncItem Row(string id, string library, string path, long size = 100, int ageDays = 60, string server = "src") => new()
    {
        SourceItemId = id,
        SourceLibraryId = library,
        SourcePath = path,
        SourceSize = size,
        SourceCreateDate = Now.AddDays(-ageDays),
        ServerKey = server,
        StorageMode = StorageMode.Link
    };

    /// <summary>
    /// Every episode of a show is one title keyed by the source and its title folder, and a film is another.
    /// True: a holder fills and drops a series whole, and two holders name the same title the same way.
    /// False: a series would be spread one episode per holder, or holders would never agree on what they hold.
    /// </summary>
    [Fact]
    public void Build_GroupsByTitleFolder_AndKeysBySourceAndPath()
    {
        var titles = PoolTitles.Build(
            new[]
            {
                Row("e1", "shows", "/media/shows/Show A/Season 1/e1.mkv"),
                Row("e2", "shows", "/media/shows/Show A/Season 2/e2.mkv", size: 50),
                Row("f1", "films", "/media/films/Film (2020)/Film.mkv"),
                Row("f2", "films", "/media/films/Film (2020)/Film - 4K.mkv")
            },
            _config,
            _ => 0,
            Now);

        Assert.Equal(new[] { "SRC|/media/films/Film (2020)", "SRC|/media/shows/Show A" }, titles.Select(t => t.Plan.TitleId));
        var show = titles.Single(t => t.Plan.TitleId.EndsWith("Show A", StringComparison.Ordinal));
        Assert.True(show.Plan.IsSeries);
        Assert.Equal(150, show.Plan.Bytes);
        Assert.Equal(new[] { "e1", "e2" }, show.Rows.Select(r => r.SourceItemId));
        Assert.Equal(("src", "SRC"), (show.ServerKey, show.SourceServerId));
        Assert.False(titles.Single(t => t.Plan.TitleId.EndsWith("(2020)", StringComparison.Ordinal)).Plan.IsSeries);
    }

    /// <summary>
    /// A file right in the library is its own title, and a row with no size, item, source, or mapping is left out.
    /// True: only files a holder can fill and check become titles.
    /// False: the planner would place titles that can never be filled.
    /// </summary>
    [Fact]
    public void Build_LeavesOutWhatCannotBeFilled()
    {
        var titles = PoolTitles.Build(
            new[]
            {
                Row("loose", "films", "/media/films/Loose.mkv"),
                Row("empty", "films", "/media/films/Empty/Empty.mkv", size: 0),
                Row(string.Empty, "films", "/media/films/NoId/NoId.mkv"),
                Row("gone", "films", "/media/films/Gone/Gone.mkv", server: "gone"),
                Row("unmapped", "music", "/media/music/Album/Track.flac")
            },
            _config,
            _ => 0,
            Now);

        Assert.Equal(new[] { "SRC|/media/films/Loose.mkv" }, titles.Select(t => t.Plan.TitleId));
    }

    /// <summary>
    /// New falls from 1 for a file just added to 0 at 30 days, taking a title's newest file, and Watching is each title's plays against the most watched.
    /// True: new and popular titles score highest.
    /// False: old titles would crowd out new ones, or plays would not count.
    /// </summary>
    [Fact]
    public void Build_ScoresNewAndWatching()
    {
        var plays = new Dictionary<string, int> { ["a1"] = 3, ["b1"] = 6 };
        var titles = PoolTitles.Build(
            new[]
            {
                Row("a1", "films", "/media/films/A/A.mkv", ageDays: 15),
                Row("a2", "films", "/media/films/A/A2.mkv", ageDays: 60),
                Row("b1", "films", "/media/films/B/B.mkv", ageDays: 0),
                Row("c1", "films", "/media/films/C/C.mkv", ageDays: 45)
            },
            _config,
            row => plays.GetValueOrDefault(row.SourceItemId),
            Now);

        var byName = titles.ToDictionary(t => t.Plan.TitleId[(t.Plan.TitleId.LastIndexOf('/') + 1)..]);
        Assert.Equal(0.5, byName["A"].Plan.New, 3);
        Assert.Equal(1, byName["B"].Plan.New, 3);
        Assert.Equal(0, byName["C"].Plan.New, 3);
        Assert.Equal(0.5, byName["A"].Plan.Watching, 3);
        Assert.Equal(1, byName["B"].Plan.Watching, 3);
        Assert.Equal(0, byName["C"].Plan.Watching, 3);
    }

    /// <summary>
    /// A title's reason is the part of its score that weighs most.
    /// True: the Pool table says why each title is held.
    /// False: a watched title would read as new, or a random pick as watched.
    /// </summary>
    [Theory]
    [InlineData(1.0, 0.0, PoolReason.New)]
    [InlineData(0.0, 1.0, PoolReason.Watching)]
    [InlineData(0.0, 0.0, PoolReason.Random)]
    public void ReasonOf_NamesTheLargestPart(double newness, double watching, PoolReason expected)
    {
        Assert.Equal(expected, PoolTitles.ReasonOf(new PlanTitle("t", 1, false, newness, watching, 0), Now));
    }

    /// <summary>
    /// A title key is the source's server ID and the title folder's path on it.
    /// True: every holder keys a title the same way.
    /// False: holders would never agree on what they hold.
    /// </summary>
    [Fact]
    public void TitleKey_JoinsServerAndPath()
    {
        Assert.Equal("SRC|/media/films/A", PoolTitles.TitleKey("SRC", "/media/films/A"));
    }
}
