using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// A film's key must be the same for every connection that knows its provider IDs, whatever the folder is called.
/// </summary>
public class TitleMatchTests
{
    /// <summary>
    /// TMDb comes first, then IMDb, and case does not matter.
    /// True: one film from two connections gets one key.
    /// False: the same film would be kept twice.
    /// </summary>
    [Fact]
    public void FilmKey_OrderAndCase()
    {
        Assert.Equal("tmdb:11", TitleMatch.FilmKey(new Dictionary<string, string> { ["Imdb"] = "tt0076759", ["tmdb"] = "11" }));
        Assert.Equal("imdb:tt0076759", TitleMatch.FilmKey(new Dictionary<string, string> { ["IMDB"] = "TT0076759" }));
    }

    /// <summary>
    /// A film with no known provider ID has no key.
    /// True: an unidentified film is never merged on a guess.
    /// False: unrelated films could be merged.
    /// </summary>
    [Fact]
    public void FilmKey_None_Null()
    {
        Assert.Null(TitleMatch.FilmKey(new Dictionary<string, string> { ["Tmdb"] = " " }));
        Assert.Null(TitleMatch.FilmKey(null));
    }
}
