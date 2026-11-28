using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Sdk.Generated.Models;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// A mapping that takes several folders on the source must never name one file here from two of them.
/// </summary>
public sealed class UpdateSyncTablesTaskSourceFoldersTests : IDisposable
{
    private readonly List<ScanSource> _sources = new();
    private readonly LibraryMapping _mapping = new() { SourceLibraryId = "lib", LocalLibraryId = "films", SourceRootPath = "/a", SourceRootPaths = new() { "/a", "/b" }, LocalRootPath = "/films" };

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var source in _sources)
        {
            source.Dispose();
        }
    }

    /// <summary>
    /// Two folders that hold the same path give one offer, the first folder's, whichever is listed first, and other paths are untouched.
    /// True: one file here never takes two sources' bytes in turn.
    /// False: the two offers would overwrite each other's download on every scan.
    /// </summary>
    [Fact]
    public void SameFileInTwoFolders_KeepsTheFirstFoldersOffer()
    {
        var fromB = Offer("/b/Film (2020)/film.mkv");
        var fromA = Offer("/a/Film (2020)/film.mkv");
        var other = Offer("/b/Other (2021)/other.mkv");

        var pairs = UpdateSyncTablesTask.SameFileInTwoFolders(new[] { fromB, fromA, other });

        var pair = Assert.Single(pairs);
        Assert.Same(fromA, pair.Kept);
        Assert.Same(fromB, pair.Dropped);
    }

    /// <summary>
    /// A mapping with one folder is never checked, so a scan of it is as it always was.
    /// True: mappings saved with one folder behave exactly as before.
    /// False: a single-folder mapping could lose offers to this check.
    /// </summary>
    [Fact]
    public void SameFileInTwoFolders_OneFolder_FindsNothing()
    {
        _mapping.SourceRootPaths = null;

        Assert.Empty(UpdateSyncTablesTask.SameFileInTwoFolders(new[] { Offer("/a/Film/film.mkv"), Offer("/a/Film/film.mkv") }));
    }

    private ContentRefreshWork Offer(string path)
    {
        var server = new SourceServer { Key = "s", Name = "s", Url = "https://s.test", Identity = new ConnectionIdentity { ServerId = "s", Accepted = true } };
        var source = new ScanSource(server, new TaskClientFactory().ClientFor(server), 0);
        _sources.Add(source);
        var json = "{\"Id\":\"" + Guid.NewGuid().ToString("N") + "\",\"Type\":\"Movie\",\"Path\":\"" + path + "\"}";
        var item = JellyfinJson.Object(Encoding.UTF8.GetBytes(json), BaseItemDto.CreateFromDiscriminatorValue)!;
        return new ContentRefreshWork(source, _mapping, item);
    }
}
