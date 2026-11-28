using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.ContentSync;

/// <summary>
/// Title matching must join titles named differently on two servers and keep apart titles that only look alike.
/// </summary>
public class TitleMatchTests
{
    private static Dictionary<string, string> P(params (string Key, string Value)[] pairs)
    {
        var map = new Dictionary<string, string>();
        foreach (var (key, value) in pairs)
        {
            map[key] = value;
        }

        return map;
    }

    /// <summary>
    /// A shared provider ID matches whatever the folders are called.
    /// True: one film named two ways is one title.
    /// False: the same film would be kept twice.
    /// </summary>
    [Fact]
    public void Same_SharedProvider_Matches()
    {
        Assert.True(TitleMatch.Same(P(("Tmdb", "11")), "Star Wars (1977)", P(("tmdb", "11")), "Star Wars Episode IV"));
    }

    /// <summary>
    /// A shared provider with different IDs does not match, even with the same folder name.
    /// True: two remakes with one name stay apart.
    /// False: a remake could replace the original.
    /// </summary>
    [Fact]
    public void Same_SharedProviderDifferentIds_NoMatch()
    {
        Assert.False(TitleMatch.Same(P(("Tmdb", "1")), "Dune", P(("Tmdb", "2")), "Dune"));
    }

    /// <summary>
    /// With no provider in common, folder names match without provider tags.
    /// True: naming schemes with tags still match.
    /// False: tagged and plain folders would be two titles.
    /// </summary>
    [Theory]
    [InlineData("Star Wars (1977)", "Star Wars (1977) [tmdbid-11]", true)]
    [InlineData("Star  Wars (1977)", "star wars (1977) {imdb-tt0076759}", true)]
    [InlineData("Star Wars (1977)", "Star Wars (1997)", false)]
    [InlineData("", "", false)]
    public void Same_ByFolder(string a, string b, bool expected)
    {
        Assert.Equal(expected, TitleMatch.Same(null, a, P(("Imdb", "x")), b));
    }
}
