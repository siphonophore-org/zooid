using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Jellyfin.Sdk.Generated.Models;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Tasks.ContentSync;

/// <summary>
/// A mapping takes the folders its source library has now, less the ones it leaves out, and never names one file here from two of them.
/// </summary>
public sealed class UpdateSyncTablesTaskSourceFoldersTests : IDisposable
{
    private readonly List<ScanSource> _sources = new();
    private readonly LibraryMapping _mapping = new() { SourceLibraryId = "lib", LocalLibraryId = "films", SourceRootPath = "/a", SourceFolders = new() { "/a", "/b" }, LocalRootPath = "/films" };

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
        _mapping.SourceFolders = null;

        Assert.Empty(UpdateSyncTablesTask.SameFileInTwoFolders(new[] { Offer("/a/Film/film.mkv"), Offer("/a/Film/film.mkv") }));
    }

    /// <summary>
    /// A scan reads the library's folders from the source, so a folder it added is taken and a folder left out stays out.
    /// True: a folder added to the source library after the mapping was saved is synced by the next scan.
    /// False: the new folder would stay out until the admin saved the mapping again.
    /// </summary>
    [Fact]
    public async Task LearnSourceFoldersAsync_SourceAddsAFolder_TakesItAndKeepsExcludedOut()
    {
        var libraryId = Guid.NewGuid();
        var mapping = new LibraryMapping { SourceLibraryId = libraryId.ToString("N"), SourceRootPath = "/a", SourceFolders = new() { "/a", "/b" }, ExcludedSourceFolders = new() { "/b" } };
        var (client, handler) = Client();
        handler.OnJson("/Zooid/Catalog/Libraries", "[{\"Name\":\"Films\",\"ItemId\":\"" + libraryId.ToString("D") + "\",\"Locations\":[\"/a\",\"/b\",\"/new\"]}]");

        var noted = new List<string>();

        var changed = await UpdateSyncTablesTask.LearnSourceFoldersAsync(client, new[] { mapping }, CancellationToken.None, (m, taken) => noted.AddRange(taken));

        Assert.Same(mapping, Assert.Single(changed));
        Assert.Equal(new[] { "/new" }, noted);
        Assert.True(mapping.HoldsSourcePath("/new/Film (2024)/film.mkv"));
        Assert.False(mapping.HoldsSourcePath("/b/Film (2024)/film.mkv"));
        Assert.Equal("/a", mapping.SourceRootPath);
        Assert.Equal("/new", mapping.SourceRootFor("/new/Film (2024)/film.mkv"));
    }

    /// <summary>
    /// A source that cannot list its libraries, or does not list the mapped one, leaves the mapping's folders as they are.
    /// True: a failed read never takes folders away or saves the config.
    /// False: a source that answered nothing would forget every folder the mapping knows.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LearnSourceFoldersAsync_LibraryNotListed_KeepsFolders(bool answers)
    {
        var mapping = new LibraryMapping { SourceLibraryId = Guid.NewGuid().ToString("N"), SourceRootPath = "/a", SourceFolders = new() { "/a", "/b" } };
        var (client, handler) = Client();
        if (answers)
        {
            handler.OnJson("/Zooid/Catalog/Libraries", "[{\"Name\":\"Other\",\"ItemId\":\"" + Guid.NewGuid().ToString("D") + "\",\"Locations\":[\"/x\"]}]");
        }

        var changed = await UpdateSyncTablesTask.LearnSourceFoldersAsync(client, new[] { mapping }, CancellationToken.None);

        Assert.Empty(changed);
        Assert.Equal(new[] { "/a", "/b" }, mapping.SourceFolders);
    }

    private (SourceServerClient Client, TaskSourceHandler Handler) Client()
    {
        var server = new SourceServer { Key = "s", Name = "s", Url = "https://s.test", Identity = new ConnectionIdentity { ServerId = "s", Accepted = true } };
        var factory = new TaskClientFactory();
        var source = new ScanSource(server, factory.ClientFor(server), 0);
        _sources.Add(source);
        return (source.Client, factory.HandlerFor(server.Key));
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
