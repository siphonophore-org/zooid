using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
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

    private ContentRefreshWork Offer(string serverKey, int rank, string folder, int height, int versions = 0, string file = "film.mkv")
    {
        var server = new SourceServer { Key = serverKey, Name = serverKey, Url = "https://" + serverKey + ".test", Identity = new ConnectionIdentity { ServerId = serverKey, Accepted = true } };
        var source = new ScanSource(server, new TaskClientFactory().ClientFor(server), rank);
        _sources.Add(source);
        var json = "{\"Id\":\"" + Guid.NewGuid().ToString("N") + "\",\"Type\":\"Movie\",\"Path\":\"/src/" + folder + "/" + file + "\",\"ProviderIds\":{\"Tmdb\":\"438631\"}," +
            "\"MediaSources\":[{\"MediaStreams\":[{\"Type\":\"Video\",\"Height\":" + height + "}]}]}";
        var item = JellyfinJson.Object(Encoding.UTF8.GetBytes(json), BaseItemDto.CreateFromDiscriminatorValue)!;
        return new ContentRefreshWork(source, new LibraryMapping { LocalLibraryId = "films", SourceRootPath = "/src", LocalRootPath = "/films", VersionsPerTitle = versions }, item, false);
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
    /// A held film that plays now keeps its folder, even when the other connection offers a better version.
    /// True: a viewer is never cut off by a version swap.
    /// False: a scan during playback would replace the file being watched.
    /// </summary>
    [Fact]
    public void FilmFoldersToDrop_HeldAndPlaying_Stays()
    {
        var hd = Offer("a", 0, "Dune (2021)", 1080);
        var uhd = Offer("b", 1, "Dune (2021) [tmdbid-438631]", 2160);
        var held = new SyncItem { ServerKey = "a", SourceItemId = hd.SourceItem.Id!.Value.ToString("N"), Status = SyncStatus.Synced, LocalPath = "/films/Dune (2021)/film.mkv", StatusDate = DateTime.UtcNow };

        var dropped = UpdateSyncTablesTask.FilmFoldersToDrop(new[] { hd, uhd }, o => o == hd ? held : null, DateTime.UtcNow, new HashSet<string> { held.LocalPath });

        Assert.Equal(new[] { uhd }, dropped.ToArray());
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

    /// <summary>
    /// With two versions per title, the weakest of three versions is left out.
    /// True: a path keeps the 4K and the 1080p and drops the 720p.
    /// False: the setting would do nothing.
    /// </summary>
    [Fact]
    public void VersionsOverTheLimit_KeepsBestTwo()
    {
        var uhd = Offer("a", 0, "Dune (2021)", 2160, versions: 2, file: "Dune - 2160p.mkv");
        var hd = Offer("a", 0, "Dune (2021)", 1080, versions: 2, file: "Dune - 1080p.mkv");
        var sd = Offer("a", 0, "Dune (2021)", 720, versions: 2, file: "Dune - 720p.mkv");

        var dropped = UpdateSyncTablesTask.VersionsOverTheLimit(new[] { uhd, hd, sd }, _ => null, DateTime.UtcNow);

        Assert.Equal(new[] { sd }, dropped.ToArray());
    }

    /// <summary>
    /// As it came keeps every version.
    /// True: the default copies the folder as it is.
    /// False: versions would be dropped by default.
    /// </summary>
    [Fact]
    public void VersionsOverTheLimit_AsItCame_KeepsAll()
    {
        var uhd = Offer("a", 0, "Dune (2021)", 2160, file: "Dune - 2160p.mkv");
        var hd = Offer("a", 0, "Dune (2021)", 1080, file: "Dune - 1080p.mkv");

        Assert.Empty(UpdateSyncTablesTask.VersionsOverTheLimit(new[] { uhd, hd }, _ => null, DateTime.UtcNow));
    }
}
