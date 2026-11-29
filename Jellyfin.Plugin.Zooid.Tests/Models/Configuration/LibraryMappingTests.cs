using Jellyfin.Plugin.Zooid.Models.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Configuration;

/// <summary>
/// A mapping takes every folder of its source library but the ones it leaves out, and finds the one that holds a path.
/// </summary>
public class LibraryMappingTests
{
    /// <summary>
    /// With no folder list, the mapping takes its one folder, and with a list it takes each, without blanks or repeats.
    /// True: a mapping saved with one folder works as it always did, and one with several takes all of them.
    /// False: a blank or repeated folder would match every path or count a file twice.
    /// </summary>
    [Fact]
    public void SourceRoots_OneFolderOrTheList()
    {
        Assert.Equal(new[] { "/src/a" }, new LibraryMapping { SourceRootPath = "/src/a" }.SourceRoots());
        Assert.Equal(new[] { "/src/a", "/src/b" }, new LibraryMapping { SourceRootPath = "/src/a", SourceFolders = new() { "/src/a", " ", "/SRC/A", "/src/b" } }.SourceRoots());
        Assert.Empty(new LibraryMapping().SourceRoots());
    }

    /// <summary>
    /// A folder left out is not taken, in any case, and the others still are.
    /// True: an admin who unticks a folder never syncs its files.
    /// False: a folder picked out would be synced anyway.
    /// </summary>
    [Fact]
    public void SourceRoots_LeavesOutExcluded()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/a", SourceFolders = new() { "/src/a", "/src/b", "/src/c" }, ExcludedSourceFolders = new() { "/SRC/B" } };

        Assert.Equal(new[] { "/src/a", "/src/c" }, mapping.SourceRoots());
        Assert.False(mapping.HoldsSourcePath("/src/b/Film/f.mkv"));
        Assert.True(mapping.HoldsSourcePath("/src/c/Film/f.mkv"));
    }

    /// <summary>
    /// A folder left out inside a taken folder keeps its files out.
    /// True: nested library folders honor the pick on the deeper one.
    /// False: the outer folder would take files from a folder the admin left out.
    /// </summary>
    [Fact]
    public void HoldsSourcePath_ExcludedInsideTaken_IsNotHeld()
    {
        var mapping = new LibraryMapping { SourceFolders = new() { "/src/b", "/src/b/kids" }, ExcludedSourceFolders = new() { "/src/b/kids" } };

        Assert.False(mapping.HoldsSourcePath("/src/b/kids/Film/f.mkv"));
        Assert.True(mapping.HoldsSourcePath("/src/b/Film/f.mkv"));
    }

    /// <summary>
    /// A mapping that leaves out every folder of its library holds no file and takes no folder.
    /// True: unticking every folder on the card takes nothing from that library.
    /// False: leaving out every folder would take them all, the opposite of what the admin picked.
    /// </summary>
    [Fact]
    public void SourceRoots_EveryFolderExcluded_TakesNothing()
    {
        var mapping = new LibraryMapping { SourceFolders = new() { "/src/a", "/src/b" }, ExcludedSourceFolders = new() { "/src/a", "/src/b" } };
        mapping.SanitizeSourceFolders();

        Assert.Empty(mapping.SourceRoots());
        Assert.False(mapping.HoldsSourcePath("/src/a/Film/f.mkv"));
    }

    /// <summary>
    /// Learning the library's folders takes a folder the source added, keeps a left out one out, and moves the main folder to the first taken.
    /// True: a folder added to the source library later is synced without the admin saving the mapping.
    /// False: a new folder would stay out until the editor was saved again.
    /// </summary>
    [Fact]
    public void LearnSourceFolders_NewFolder_IsTaken()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/b", SourceFolders = new() { "/src/a", "/src/b" }, ExcludedSourceFolders = new() { "/src/a" } };

        var changed = mapping.LearnSourceFolders(new[] { "/src/a", "/src/b", " /src/new " });

        Assert.True(changed);
        Assert.Equal(new[] { "/src/b", "/src/new" }, mapping.SourceRoots());
        Assert.Equal("/src/b", mapping.SourceRootPath);
        Assert.True(mapping.HoldsSourcePath("/src/new/Film/f.mkv"));
    }

    /// <summary>
    /// The same folders again change nothing, and an empty answer keeps what the mapping knew.
    /// True: a scan saves the config only when the source library changed, and a failed read never forgets the folders.
    /// False: every scan would save the config, or a source that answered nothing would take every folder away.
    /// </summary>
    [Fact]
    public void LearnSourceFolders_SameOrEmpty_ChangesNothing()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/a", SourceFolders = new() { "/src/a", "/src/b" } };

        Assert.False(mapping.LearnSourceFolders(new[] { "/src/a", "/src/b" }));
        Assert.False(mapping.LearnSourceFolders(System.Array.Empty<string>()));
        Assert.Equal(new[] { "/src/a", "/src/b" }, mapping.SourceFolders);
    }

    /// <summary>
    /// When the source drops the main folder, the first folder still taken becomes the main one.
    /// True: paths translate from a folder the library still has.
    /// False: the main folder would name a folder the source no longer offers.
    /// </summary>
    [Fact]
    public void LearnSourceFolders_MainFolderGone_MovesToFirstTaken()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/a", SourceFolders = new() { "/src/a", "/src/b" } };

        Assert.True(mapping.LearnSourceFolders(new[] { "/src/b", "/src/c" }));
        Assert.Equal("/src/b", mapping.SourceRootPath);
    }

    /// <summary>
    /// The folder that holds a path is the deepest one that does, on either separator and in any case, and a path in no folder is held by none.
    /// True: a file in the second folder translates from that folder, and nested folders pick the nearer one.
    /// False: a file could translate from the wrong folder and land at a wrong path, or a sibling folder with a shared prefix would match.
    /// </summary>
    [Fact]
    public void SourceRootFor_DeepestHolder()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/a", SourceFolders = new() { "/src/a", "/src/b", "/src/b/kids" } };

        Assert.Equal("/src/b", mapping.SourceRootFor("/src/b/Film/f.mkv"));
        Assert.Equal("/src/b/kids", mapping.SourceRootFor("/src/b/kids/Film/f.mkv"));
        Assert.Equal("/src/b", mapping.SourceRootFor(@"\SRC\B\Film\f.mkv"));
        Assert.Equal("/src/a", mapping.SourceRootFor("/src/bb/Film/f.mkv"));
        Assert.True(mapping.HoldsSourcePath("/src/b/Film/f.mkv"));
        Assert.False(mapping.HoldsSourcePath("/src/bb/Film/f.mkv"));
        Assert.False(mapping.HoldsSourcePath(null));
    }

    /// <summary>
    /// Learning the folders reports the folders the source added that the mapping takes, and none the first time.
    /// True: the scan can say which folders it started taking on its own.
    /// False: a folder would start syncing with nothing on the Activity page to say so.
    /// </summary>
    [Fact]
    public void LearnSourceFolders_SourceAddsAFolder_ReportsItTaken()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/a" };
        Assert.True(mapping.LearnSourceFolders(new[] { "/src/a", "/src/b" }, out var first));
        Assert.Empty(first);

        mapping.ExcludedSourceFolders = new() { "/src/b" };
        Assert.True(mapping.LearnSourceFolders(new[] { "/src/a", "/src/b", "/src/c" }, out var taken));

        Assert.Equal(new[] { "/src/c" }, taken);
        Assert.True(mapping.HoldsSourcePath("/src/c/Film/f.mkv"));
    }

    /// <summary>
    /// A mapping that leaves out every folder it knew also leaves out a folder the source adds.
    /// True: unticking every folder keeps the library out even as the source grows.
    /// False: a new folder on the source would start syncing a library the admin turned away.
    /// </summary>
    [Fact]
    public void LearnSourceFolders_EveryFolderLeftOut_LeavesTheNewOneOut()
    {
        var mapping = new LibraryMapping { SourceFolders = new() { "/src/a", "/src/b" }, ExcludedSourceFolders = new() { "/src/a", "/src/b" } };

        Assert.True(mapping.LearnSourceFolders(new[] { "/src/a", "/src/b", "/src/c" }, out var taken));

        Assert.Empty(taken);
        Assert.Empty(mapping.SourceRoots());
        Assert.Contains("/src/c", mapping.ExcludedSourceFolders!);
    }
}
