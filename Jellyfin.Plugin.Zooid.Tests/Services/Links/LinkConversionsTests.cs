using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>Asking a source to convert a link that is about to play, and falling back to the original.</summary>
public sealed class LinkConversionsTests
{
    private static readonly Guid Item = Guid.NewGuid();
    private static readonly Guid User = Guid.NewGuid();

    private static Task<LinkConversion?> Open(ConvertedLink film, Guid? user = null)
        => film.Conversions.OpenAsync(film.Link, Item, Item, user ?? User, CancellationToken.None);

    /// <summary>
    /// Two users play one link whose source converts.
    /// True: each has a stream of their own, under an ID that is not the item's, and it is found until it is closed.
    /// False: one user would move the other's place, or the converted stream would be taken for the file itself.
    /// </summary>
    [Fact]
    public async Task Open_Converted_IsKeptPerUser()
    {
        var film = new ConvertedLink();
        var other = Guid.NewGuid();

        var mine = (await Open(film))!;
        var theirs = (await Open(film, user: other))!;

        Assert.Equal(3, new[] { mine.Id, theirs.Id, Item.ToString("N") }.Distinct().Count());
        Assert.Equal(ConvertedLink.StreamId, film.Conversions.Find(mine.Id)!.Stream.StreamId);
        Assert.Equal(2, film.Conversions.ForItem(Item).Count);

        film.Conversions.Close(Item, User);
        Assert.Null(film.Conversions.Find(mine.Id));
        Assert.Same(theirs, Assert.Single(film.Conversions.ForItem(Item)));
    }

    /// <summary>
    /// The source says the original fits, answers nonsense, refuses, is an older version, or cannot be reached.
    /// True: the original plays each time, and a stream from before is forgotten.
    /// False: a link that plays would stop playing.
    /// </summary>
    /// <param name="answer">What the source does.</param>
    [Theory]
    [InlineData("original")]
    [InlineData("no tracks")]
    [InlineData("bad id")]
    [InlineData("403")]
    [InlineData("404")]
    [InlineData("down")]
    public async Task Open_NotConverted_PlaysTheOriginal(string answer)
    {
        var film = new ConvertedLink();
        var before = (await Open(film))!;
        film.Answer = _ => answer switch
        {
            "original" => ConvertedLink.Json(new ConvertedStreamAnswer()),
            "no tracks" => ConvertedLink.Json(new ConvertedStreamAnswer { StreamId = ConvertedLink.StreamId, RunTimeTicks = 5 }),
            "bad id" => ConvertedLink.Json(new ConvertedStreamAnswer { StreamId = "../../secret", RunTimeTicks = 5, Streams = film.Stream.Streams }),
            "403" => new HttpResponseMessage(HttpStatusCode.Forbidden),
            "404" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => throw new HttpRequestException("down")
        };

        Assert.Null(await Open(film));

        Assert.Null(film.Conversions.Find(before.Id));
    }

    /// <summary>
    /// This server converts downloads only, or the link's server is turned off.
    /// True: no source is asked.
    /// False: streams would be converted against the setting.
    /// </summary>
    [Fact]
    public async Task Open_NotWanted_AsksNobody()
    {
        var downloads = new ConvertedLink(ConversionUse.Downloads);
        Assert.Null(await Open(downloads));
        Assert.False(downloads.Conversions.Wanted);

        var off = new ConvertedLink(ConversionUse.Both);
        off.Config.Configuration.Servers[0].IsEnabled = false;
        Assert.Null(await Open(off));

        Assert.Empty(downloads.Asked.Concat(off.Asked));
    }

    /// <summary>
    /// Another server holds the film in the wanted format.
    /// True: its copy is streamed as a file of its own, with its own size, and no server converts anything.
    /// False: a film would be converted again that the pool has already, or the copy's size would pass for the link's.
    /// </summary>
    [Fact]
    public async Task Open_CopyElsewhere_IsStreamedAsAFile()
    {
        var film = new ConvertedLink();
        var copy = new LinkCopyOffer { ItemId = new string('d', 32), Size = 300, Extension = ".mp4", RunTimeTicks = 50, Streams = film.Stream.Streams, Conversion = new ConversionRecord(900, "x") };
        film.Offers = [film.Offer("c", SourceFile.MatchingCopy, copy), film.Offer("a", SourceFile.Convertible)];

        var opened = (await Open(film))!;

        Assert.Equal((copy.ItemId, "c", 300L, "/media/Film.mp4"), (opened.Copy!.LinkId, opened.Copy.ServerKey, opened.Copy.Size, opened.Copy.CopiedPath));
        Assert.Equal(900, opened.Link.Size);
        Assert.Empty(film.Asked);
    }

    /// <summary>
    /// A user picks another sound track, by when another server looks less busy, and later one turns up with a finished copy.
    /// True: the stream stays where it runs, and moves only for the copy.
    /// False: a viewer's own stream would send them from server to server.
    /// </summary>
    [Fact]
    public async Task Open_Again_StaysWithItsServer()
    {
        var film = new ConvertedLink();
        film.Config.Configuration.Servers.Add(new SourceServer { Key = "b", Url = "http://b:8096", Identity = new ConnectionIdentity { Accepted = true, ServerId = new string('2', 32) }, Mode = ServerMode.Pull });
        film.Offers = [film.Offer("a", SourceFile.Convertible), film.Offer("b", SourceFile.Convertible)];
        Assert.Equal("a", (await Open(film))!.Route.ServerKey);

        film.Offers = [film.Offer("b", SourceFile.Convertible), film.Offer("a", SourceFile.Convertible)];
        Assert.Equal("a", (await Open(film))!.Route.ServerKey);

        var copy = new LinkCopyOffer { ItemId = new string('d', 32), Size = 300, Extension = ".mp4", RunTimeTicks = 50, Streams = film.Stream.Streams };
        film.Offers = [film.Offer("b", SourceFile.MatchingCopy, copy), film.Offer("a", SourceFile.Convertible)];
        Assert.Equal("b", (await Open(film))!.Route.ServerKey);
    }

    /// <summary>
    /// The best server cannot convert right now, says the original fits, or only has the original.
    /// True: the next one is asked in the first case, and nobody else in the others.
    /// False: a film that fits would be converted after all by another server.
    /// </summary>
    [Fact]
    public async Task Open_AsksTheNext_UnlessTheOriginalFits()
    {
        var film = new ConvertedLink();
        film.Offers = [film.Offer("a", SourceFile.Convertible), film.Offer("a", SourceFile.Convertible), film.Offer("a", SourceFile.Original), film.Offer("a", SourceFile.Convertible)];
        film.Answer = _ => ConvertedLink.Json(new ConvertedStreamAnswer());
        Assert.Null(await Open(film));
        Assert.Equal(2, film.Asked.Count);

        film.Asked.Clear();
        film.Answer = _ => ConvertedLink.Json(new ConvertedStreamAnswer { Fits = true });
        Assert.Null(await Open(film));
        Assert.Single(film.Asked);
    }

    /// <summary>
    /// A stream is long unused when another is opened.
    /// True: it is forgotten.
    /// False: the list would grow for as long as the server runs.
    /// </summary>
    [Fact]
    public async Task Open_ForgetsOldStreams()
    {
        var film = new ConvertedLink();
        var old = (await Open(film))!;

        film.Time.Advance(TimeSpan.FromHours(13));
        await Open(film, user: Guid.NewGuid());

        Assert.Null(film.Conversions.Find(old.Id));
    }
}
