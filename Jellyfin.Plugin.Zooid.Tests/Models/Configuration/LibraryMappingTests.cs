using Jellyfin.Plugin.Zooid.Models.Configuration;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Models.Configuration;

/// <summary>
/// A mapping names the folders it takes on the source and finds the one that holds a path.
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
        Assert.Equal(new[] { "/src/a", "/src/b" }, new LibraryMapping { SourceRootPath = "/src/a", SourceRootPaths = new() { "/src/a", " ", "/SRC/A", "/src/b" } }.SourceRoots());
        Assert.Empty(new LibraryMapping().SourceRoots());
    }

    /// <summary>
    /// The folder that holds a path is the deepest one that does, on either separator and in any case, and a path in no folder is held by none.
    /// True: a file in the second folder translates from that folder, and nested folders pick the nearer one.
    /// False: a file could translate from the wrong folder and land at a wrong path, or a sibling folder with a shared prefix would match.
    /// </summary>
    [Fact]
    public void SourceRootFor_DeepestHolder()
    {
        var mapping = new LibraryMapping { SourceRootPath = "/src/a", SourceRootPaths = new() { "/src/a", "/src/b", "/src/b/kids" } };

        Assert.Equal("/src/b", mapping.SourceRootFor("/src/b/Film/f.mkv"));
        Assert.Equal("/src/b/kids", mapping.SourceRootFor("/src/b/kids/Film/f.mkv"));
        Assert.Equal("/src/b", mapping.SourceRootFor(@"\SRC\B\Film\f.mkv"));
        Assert.Equal("/src/a", mapping.SourceRootFor("/src/bb/Film/f.mkv"));
        Assert.True(mapping.HoldsSourcePath("/src/b/Film/f.mkv"));
        Assert.False(mapping.HoldsSourcePath("/src/bb/Film/f.mkv"));
        Assert.False(mapping.HoldsSourcePath(null));
    }
}
