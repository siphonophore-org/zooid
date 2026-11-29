using System;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Queue;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Queue;

/// <summary>
/// Hint mapping finds the library mappings a path belongs to, on either side, and ignores disabled ones.
/// </summary>
public class HintMappingTests
{
    private static SourceServer Peer(bool enabled = true) => new()
    {
        Name = "peer",
        LibraryMappings =
        {
            new LibraryMapping { SourceRootPath = "/peer/Movies", LocalRootPath = "/local/Movies", IsEnabled = enabled },
            new LibraryMapping { SourceRootPath = "/peer/Shows", LocalRootPath = "/local/Shows", IsEnabled = true }
        }
    };

    /// <summary>
    /// The sending side matches local roots, the receiving side source roots.
    /// True: a hint and a scan land on the same local object.
    /// False: a hint could apply to the wrong library.
    /// </summary>
    [Fact]
    public void FindsMappingsOnBothSides()
    {
        var peer = Peer();
        Assert.Equal("/peer/Movies", HintMapping.FindByLocalPath(peer, "/local/Movies/A (2020)/A.mp4")?.SourceRootPath);
        Assert.Null(HintMapping.FindByLocalPath(peer, "/local/Music/song.flac"));

        Assert.Equal("/local/Shows", HintMapping.FindBySourcePath(peer, "/peer/Shows/S/Season 01/e.mp4")?.LocalRootPath);
    }

    /// <summary>
    /// Disabled mappings do not carry hints.
    /// True: switching a mapping off stops both the scan and the hints for it.
    /// False: a disabled library would keep syncing through hints.
    /// </summary>
    [Fact]
    public void DisabledMappings_AreIgnored()
    {
        var peer = Peer(enabled: false);
        Assert.Null(HintMapping.FindByLocalPath(peer, "/local/Movies/A/A.mp4"));
    }

    /// <summary>
    /// Root matching is by whole path segment, in either separator and any case.
    /// True: a library at /media/Movies does not claim /media/Movies2.
    /// False: a sibling folder with a shared prefix would route to the wrong library.
    /// </summary>
    [Theory]
    [InlineData("/media/Movies/A/a.mp4", "/media/Movies", true)]
    [InlineData("/media/Movies", "/media/Movies/", true)]
    [InlineData("/media/Movies2/A/a.mp4", "/media/Movies", false)]
    [InlineData("C:\\Media\\Movies\\a.mp4", "c:/media/movies", true)]
    [InlineData("/x", "", false)]
    public void IsUnder_MatchesSegments(string path, string root, bool expected)
    {
        Assert.Equal(expected, HintMapping.IsUnder(path, root));
    }

    /// <summary>
    /// A change goes to a peer when it lies in a library offered to that peer, with no mapping needed, or under a mapping the peer fills here.
    /// True: a server that only sends tells the peer about changes in the libraries it offers, and nothing else.
    /// False: a Push connection, which maps nothing, would never send a change, or a library not offered would be announced.
    /// </summary>
    [Theory]
    [InlineData("/local/Movies/A/A.mp4", "movies", true)]
    [InlineData("/local/Movies/A/A.mp4", "", false)]
    [InlineData("/local/Other/A/A.mp4", "movies", false)]
    [InlineData("", "movies", false)]
    public void Sends_OfferedLibraryWithoutMapping(string path, string offer, bool expected)
    {
        var movies = Guid.NewGuid();
        var peer = new SourceServer { Mode = ServerMode.Push };
        if (offer.Length > 0)
        {
            peer.OfferedLibraryIds.Add(movies.ToString("N"));
        }

        var libraries = new[]
        {
            new VirtualFolderInfo { ItemId = movies.ToString("N"), Locations = new[] { "/local/Movies" } },
            new VirtualFolderInfo { ItemId = Guid.NewGuid().ToString("N"), Locations = new[] { "/local/Other" } }
        };

        Assert.Equal(expected, HintMapping.Sends(peer, path, libraries));
    }

    /// <summary>
    /// A peer that maps a library here still hears of its changes when nothing is offered to it.
    /// True: a Sync connection keeps sending what it maps.
    /// False: a connection that maps a library would stop hearing of changes to it.
    /// </summary>
    [Fact]
    public void Sends_MappedWithoutOffer()
    {
        Assert.True(HintMapping.Sends(Peer(), "/local/Shows/S/S.mp4", Array.Empty<VirtualFolderInfo>()));
    }

    /// <summary>
    /// The deepest library root that holds a path is the one meant for it, whatever order the mappings were added in.
    /// True: a folder mapped on its own is not swallowed by a mapping of the whole drive.
    /// False: a hint maps to the wrong library and lands at the wrong local path.
    /// </summary>
    [Fact]
    public void Find_NestedRoots_PicksTheMostSpecific()
    {
        var peer = new SourceServer
        {
            LibraryMappings =
            {
                new LibraryMapping { SourceRootPath = "/peer", LocalRootPath = "/local/all", IsEnabled = true },
                new LibraryMapping { SourceRootPath = "/peer/Movies", LocalRootPath = "/local/Movies", IsEnabled = true }
            }
        };
        var local = new SourceServer
        {
            LibraryMappings =
            {
                new LibraryMapping { SourceRootPath = "/peer", LocalRootPath = "/local", IsEnabled = true },
                new LibraryMapping { SourceRootPath = "/peer/Movies", LocalRootPath = "/local/Movies", IsEnabled = true }
            }
        };

        Assert.Equal("/local/Movies", HintMapping.FindBySourcePath(peer, "/peer/Movies/A/a.mp4")?.LocalRootPath);
        Assert.Equal("/local/all", HintMapping.FindBySourcePath(peer, "/peer/Shows/S/e.mp4")?.LocalRootPath);
        Assert.Equal("/peer/Movies", HintMapping.FindByLocalPath(local, "/local/Movies/A/a.mp4")?.SourceRootPath);
    }

    /// <summary>
    /// A folder the mapping leaves out inside a folder it takes holds no hint, while the rest of the outer folder does.
    /// True: a change in a left out folder is never applied here, the same as the scan leaves it out.
    /// False: a hint would pull a file from a folder the admin left out.
    /// </summary>
    [Fact]
    public void FindBySourcePath_LeftOutInsideTaken_FindsNothing()
    {
        var peer = new SourceServer
        {
            LibraryMappings =
            {
                new LibraryMapping { SourceFolders = new() { "/peer", "/peer/Kids" }, ExcludedSourceFolders = new() { "/peer/Kids" }, LocalRootPath = "/local", IsEnabled = true }
            }
        };

        Assert.Null(HintMapping.FindBySourcePath(peer, "/peer/Kids/A/a.mp4"));
        Assert.Equal("/local", HintMapping.FindBySourcePath(peer, "/peer/Movies/A/a.mp4")?.LocalRootPath);
    }
}
