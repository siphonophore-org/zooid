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
/// One film offered by two connections under different folder names must be kept once, by the version rule.
/// </summary>
public sealed class UpdateSyncTablesTaskFilmFoldersTests : IDisposable
{
    private readonly List<ScanSource> _sources = new();

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var source in _sources)
        {
            source.Dispose();
        }
    }

    private ContentRefreshWork Offer(string serverKey, int rank, string folder, int height)
    {
        var server = new SourceServer { Key = serverKey, Name = serverKey, Url = "https://" + serverKey + ".test", Identity = new ConnectionIdentity { ServerId = serverKey, Accepted = true } };
        var source = new ScanSource(server, new TaskClientFactory().ClientFor(server), rank);
        _sources.Add(source);
        var json = "{\"Id\":\"" + Guid.NewGuid().ToString("N") + "\",\"Type\":\"Movie\",\"Path\":\"/src/" + folder + "/film.mkv\",\"ProviderIds\":{\"Tmdb\":\"438631\"}," +
            "\"MediaSources\":[{\"MediaStreams\":[{\"Type\":\"Video\",\"Height\":" + height + "}]}]}";
        var item = JellyfinJson.Object(Encoding.UTF8.GetBytes(json), BaseItemDto.CreateFromDiscriminatorValue)!;
        return new ContentRefreshWork(source, new LibraryMapping { LocalLibraryId = "films", SourceRootPath = "/src", LocalRootPath = "/films" }, item, false);
    }

    /// <summary>
    /// The 4K offer wins, and the other connection's folder of the same film is left out.
    /// True: a film named two ways is kept once, at the best version.
    /// False: both folders would be copied and the film would show twice.
    /// </summary>
    [Fact]
    public void FilmFoldersToDrop_SameFilmTwoNames_KeepsBest()
    {
        var hd = Offer("a", 0, "Dune (2021)", 1080);
        var uhd = Offer("b", 1, "Dune (2021) [tmdbid-438631]", 2160);

        var dropped = UpdateSyncTablesTask.FilmFoldersToDrop(new[] { hd, uhd }, _ => null, DateTime.UtcNow);

        Assert.Equal(new[] { hd }, dropped.ToArray());
    }

    /// <summary>
    /// Two films from one connection are never merged, even with one ID.
    /// True: a connection's own library is taken as it is.
    /// False: a connection's second copy of a film would vanish.
    /// </summary>
    [Fact]
    public void FilmFoldersToDrop_OneConnection_NothingDropped()
    {
        var first = Offer("a", 0, "Dune (2021)", 1080);
        var second = Offer("a", 0, "Dune Part One (2021)", 2160);

        Assert.Empty(UpdateSyncTablesTask.FilmFoldersToDrop(new[] { first, second }, _ => null, DateTime.UtcNow));
    }
}
