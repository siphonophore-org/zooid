using System;
using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Export;
using Jellyfin.Plugin.Zooid.Services.Export;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Export;

/// <summary>
/// Imported history must land on the right local item, even when paths differ between servers.
/// </summary>
public class ItemKeyIndexTests
{
    private static readonly Guid Movie = Guid.NewGuid();
    private static readonly Guid Episode = Guid.NewGuid();

    private static ItemKeyIndex Index()
    {
        var index = new ItemKeyIndex();
        index.Add(new ExportedItemKey { Kind = "Movie", ProviderIds = new Dictionary<string, string> { ["Tmdb"] = "11" }, Library = "Films", RelativePath = "Star Wars/sw.mkv" }, Movie);
        index.Add(new ExportedItemKey { Kind = "Episode", SeriesProviderIds = new Dictionary<string, string> { ["Tvdb"] = "79168" }, Season = 1, Episode = 2, Library = "TV", RelativePath = "Friends/S01/e2.mkv" }, Episode);
        return index;
    }

    /// <summary>
    /// A provider ID finds the item whatever its path.
    /// True: history moves across servers with other folder names.
    /// False: renamed folders would lose every watch.
    /// </summary>
    [Fact]
    public void Find_ByProvider()
    {
        Assert.Equal(Movie, Index().Find(new ExportedItemKey { Kind = "Movie", ProviderIds = new Dictionary<string, string> { ["tmdb"] = "11" }, Library = "Other", RelativePath = "x.mkv" }));
    }

    /// <summary>
    /// An episode is found by its series and number.
    /// True: an episode with no IDs of its own still matches.
    /// False: most episodes would be unmatched.
    /// </summary>
    [Fact]
    public void Find_ByEpisode()
    {
        Assert.Equal(Episode, Index().Find(new ExportedItemKey { Kind = "Episode", SeriesProviderIds = new Dictionary<string, string> { ["Tvdb"] = "79168" }, Season = 1, Episode = 2 }));
    }

    /// <summary>
    /// With no IDs, the library and path find the item.
    /// True: files with no metadata still match.
    /// False: unidentified files would be unmatched.
    /// </summary>
    [Fact]
    public void Find_ByPath()
    {
        Assert.Equal(Movie, Index().Find(new ExportedItemKey { Kind = "Movie", Library = "films", RelativePath = "star wars/sw.mkv" }));
    }

    /// <summary>
    /// A provider ID on another kind of item does not match.
    /// True: a series ID never lands history on a film.
    /// False: history could land on the wrong item.
    /// </summary>
    [Fact]
    public void Find_OtherKind_NoMatch()
    {
        Assert.Null(Index().Find(new ExportedItemKey { Kind = "Series", ProviderIds = new Dictionary<string, string> { ["Tmdb"] = "11" } }));
    }
}
