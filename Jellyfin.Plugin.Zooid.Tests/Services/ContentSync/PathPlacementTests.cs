using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// A split library must place title folders by its rule, never split one, and move one only when it truly must.
/// </summary>
public class PathPlacementTests
{
    private const long G = 1_000_000_000;
    private static readonly DateTime Now = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// Balanced picks the least full disk by share, not the one with most free bytes.
    /// True: a small disk and a big one fill at the same rate.
    /// False: everything would land on the biggest disk.
    /// </summary>
    [Fact]
    public void PickNew_Balanced_LeastFullByShare()
    {
        var paths = new[] { new PathRoom("/big", 10_000 * G, 4_000 * G), new PathRoom("/small", 1_000 * G, 900 * G) };

        Assert.Equal("/small", PathPlacement.PickNew(SplitRule.Balanced, paths, 10 * G));
    }

    /// <summary>
    /// Fill in order takes the first path with room.
    /// True: the first disk fills before the second is used.
    /// False: the rule would spread files.
    /// </summary>
    [Fact]
    public void PickNew_FillInOrder_FirstWithRoom()
    {
        var paths = new[] { new PathRoom("/a", 100 * G, 5 * G), new PathRoom("/b", 100 * G, 90 * G) };

        Assert.Equal("/a", PathPlacement.PickNew(SplitRule.FillInOrder, paths, 1 * G));
        Assert.Equal("/b", PathPlacement.PickNew(SplitRule.FillInOrder, paths, 10 * G));
    }

    /// <summary>
    /// With no room anywhere the title waits.
    /// True: nothing is removed to make room.
    /// False: a write would fail mid download.
    /// </summary>
    [Fact]
    public void PickNew_NoRoom_Null()
    {
        Assert.Null(PathPlacement.PickNew(SplitRule.Balanced, new[] { new PathRoom("/a", 100 * G, 1 * G) }, 5 * G));
    }

    /// <summary>
    /// A move needs room for the folder, the new file, and a margin.
    /// True: a 2 TB series never moves to fit a small episode onto a disk that is nearly full too.
    /// False: moves would ping-pong between full disks.
    /// </summary>
    [Fact]
    public void PickMove_NeedsFolderPlusMargin()
    {
        var paths = new[] { new PathRoom("/a", 4000 * G, 1 * G), new PathRoom("/b", 4000 * G, 2100 * G), new PathRoom("/c", 4000 * G, 2300 * G) };

        var target = PathPlacement.PickMove("/a", paths, 2000 * G, 2 * G, null, new HashSet<string>(), Now);

        Assert.Equal("/c", target);
    }

    /// <summary>
    /// A folder that moved within 30 days does not move again, and a path takes one moved folder a day.
    /// True: moves hold back.
    /// False: big folders could shuffle between disks every run.
    /// </summary>
    [Fact]
    public void PickMove_CooldownAndDailyCap()
    {
        var paths = new[] { new PathRoom("/a", 100 * G, 0), new PathRoom("/b", 100 * G, 90 * G) };

        Assert.Null(PathPlacement.PickMove("/a", paths, 10 * G, 1 * G, Now.AddDays(-5), new HashSet<string>(), Now));
        Assert.Null(PathPlacement.PickMove("/a", paths, 10 * G, 1 * G, null, new HashSet<string> { "/b" }, Now));
        Assert.Equal("/b", PathPlacement.PickMove("/a", paths, 10 * G, 1 * G, Now.AddDays(-31), new HashSet<string>(), Now));
    }

    /// <summary>
    /// The title folder is the first folder under the mapped path.
    /// True: every file of a show maps to one folder.
    /// False: a show could be split across disks.
    /// </summary>
    [Theory]
    [InlineData("/tv", "/tv/Friends/Season 1/e1.mkv", "Friends")]
    [InlineData("/tv/", "/tv/Dune (2021)/Dune.mkv", "Dune (2021)")]
    [InlineData("/tv", "/tv/loose.mkv", null)]
    [InlineData("/tv", "/tvx/Friends/e1.mkv", null)]
    [InlineData("D:\\TV", "D:\\TV\\Friends\\e1.mkv", "Friends")]
    public void TitleFolder_FirstFolderUnderRoot(string root, string file, string? expected)
    {
        Assert.Equal(expected, PathPlacement.TitleFolder(root, file));
    }
}
