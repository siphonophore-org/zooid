using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>A play of a link becomes a play of its converted stream, and players never see the difference.</summary>
public sealed partial class LinkPlaybackFilterTests
{
    private string Version => _movie.Id.ToString("N");

    private LinkPlaybackFilter Filter(ConvertedLink film)
        => new(_library, new LinkFakeRegistry().Add(film.Link), _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, conversions: film.Conversions);

    private ActionExecutingContext Play(bool? transcodes = null, bool profile = true, int? subtitle = null)
    {
        var context = Executing("MediaInfo", "GetPostedPlaybackInfo", User);
        context.ActionArguments["playbackInfoDto"] = new Posted(profile ? new object() : null, transcodes, subtitle);
        return context;
    }

    private static string? SourceOf(ActionExecutingContext context) => context.ActionArguments.TryGetValue("mediaSourceId", out var id) ? (string?)id : null;

    /// <summary>
    /// A user plays a link, its stream is then read, and a subtitle is asked for under the converted stream's ID.
    /// True: playback and the stream read the converted stream, and the subtitle the original.
    /// False: the original would stream after all, or subtitles would fail.
    /// </summary>
    [Fact]
    public async Task Play_Converted_IsReadFromTheConvertedStream()
    {
        var film = new ConvertedLink();
        var filter = Filter(film);
        var id = LinkConversions.IdFor(_movie.Id, User);
        var play = Play();
        var stream = Executing("DynamicHls", "GetMasterHlsVideoPlaylist", User);
        stream.ActionArguments["mediaSourceId"] = Version;
        var subtitle = Executing("Subtitle", "GetSubtitle", User);
        subtitle.ActionArguments["routeMediaSourceId"] = id;

        Assert.True(await Run(filter, play));
        Assert.True(await Run(filter, stream));
        Assert.True(await Run(filter, subtitle));

        Assert.Equal((id, id), (SourceOf(play), SourceOf(stream)));
        Assert.Equal(Version, subtitle.ActionArguments["routeMediaSourceId"]);
    }

    /// <summary>
    /// A player that takes files only as they are plays a link, then a request only reads about the file.
    /// True: the original plays with nothing asked of the source, and reading about a file leaves a play alone.
    /// False: that player would get a stream it cannot use, or a page would cut off what is playing.
    /// </summary>
    [Fact]
    public async Task Play_NoTranscoding_PlaysTheOriginal()
    {
        var film = new ConvertedLink();
        var filter = Filter(film);
        await Run(filter, Play());

        var info = Play(profile: false);
        await Run(filter, info);
        Assert.Null(SourceOf(info));
        Assert.NotNull(film.Conversions.Find(LinkConversions.IdFor(_movie.Id, User)));

        var direct = Play(transcodes: false);
        await Run(filter, direct);
        Assert.Null(SourceOf(direct));
        Assert.Null(film.Conversions.Find(LinkConversions.IdFor(_movie.Id, User)));
        Assert.Single(film.Asked);
    }

    /// <summary>
    /// Jellyfin answers a play with the original and its converted stream.
    /// True: the player sees one version, under the ID it knows, with no address of this server.
    /// False: it would offer the film twice, mark the wrong item, or learn the link's secret.
    /// </summary>
    [Fact]
    public async Task Answer_ShowsOneVersionUnderItsOwnId()
    {
        var film = new ConvertedLink();
        var filter = Filter(film);
        await Run(filter, Play());
        var id = LinkConversions.IdFor(_movie.Id, User);
        var answer = new PlaybackInfoResponse
        {
            MediaSources =
            [
                new MediaSourceInfo { Id = Version, Path = LinkUrl },
                new MediaSourceInfo
                {
                    Id = id,
                    Path = $"http://127.0.0.1:8096/Zooid/Videos/aaaa/Converted/{id}/main.mpd?k=secret",
                    TranscodingUrl = $"/videos/x/master.m3u8?MediaSourceId={id}",
                    MediaStreams = [new MediaStream { Type = MediaStreamType.Subtitle, DeliveryUrl = $"/Videos/x/{id}/Subtitles/4/0/Stream.vtt" }]
                }
            ]
        };

        Assert.True(await RunResult(filter, new ObjectResult(answer)));

        var source = Assert.Single(answer.MediaSources);
        Assert.Equal((Version, (string?)null, (long?)null), (source.Id, source.Path, source.Size));
        Assert.Equal($"/videos/x/master.m3u8?MediaSourceId={Version}", source.TranscodingUrl);
        Assert.Equal($"/Videos/x/{Version}/Subtitles/4/0/Stream.vtt", source.MediaStreams[0].DeliveryUrl);
    }

    /// <summary>
    /// A second user presses play and gets the original, while Jellyfin also lists the first user's converted stream.
    /// True: the second user is answered with the original alone, and the first with their own stream.
    /// False: two users would share one stream and one place in it, past the limit their source set.
    /// </summary>
    [Fact]
    public async Task Answer_LeavesOutTheStreamOfAnotherUser()
    {
        var film = new ConvertedLink();
        var filter = Filter(film);
        await Run(filter, Play());
        PlaybackInfoResponse Both() => new()
        {
            MediaSources = [new MediaSourceInfo { Id = Version, Path = LinkUrl, Name = "original" }, new MediaSourceInfo { Id = LinkConversions.IdFor(_movie.Id, User), Name = "converted" }]
        };
        var (theirs, mine) = (Both(), Both());

        await filter.OnResultExecutionAsync(
            new ResultExecutingContext(Executing("MediaInfo", "GetPostedPlaybackInfo", Guid.NewGuid()), new List<IFilterMetadata>(), new ObjectResult(theirs), new object()),
            () => Task.FromResult<ResultExecutedContext>(null!));
        await RunResult(filter, new ObjectResult(mine));

        Assert.Equal("original", Assert.Single(theirs.MediaSources).Name);
        Assert.Equal("converted", Assert.Single(mine.MediaSources).Name);
    }

    /// <summary>
    /// A film has a text and an image subtitle. The user plays it, then picks each.
    /// True: the answer also lists the image subtitle as one that needs a new stream, and picking it plays the original while the text one keeps the converted stream.
    /// False: the subtitle could not be picked, or the stream would stop since it has no such track.
    /// </summary>
    [Fact]
    public async Task Play_WithAnImageSubtitle_PlaysTheOriginal()
    {
        var film = new ConvertedLink();
        var (sources, stub) = InterfaceStub.Create<IMediaSourceManager>();
        stub.Answer(nameof(IMediaSourceManager.GetMediaStreams), _ => new List<MediaStream>
        {
            new() { Type = MediaStreamType.Subtitle, Index = 3, Codec = "subrip" },
            new() { Type = MediaStreamType.Subtitle, Index = 4, Codec = "PGSSUB" }
        });
        using var services = new ServiceCollection().AddSingleton(sources).BuildServiceProvider();
        var filter = new LinkPlaybackFilter(_library, new LinkFakeRegistry().Add(film.Link), _grants, _chooser, NullLogger<LinkPlaybackFilter>.Instance, services: services, conversions: film.Conversions);
        var id = LinkConversions.IdFor(_movie.Id, User);
        await Run(filter, Play());
        var answer = new PlaybackInfoResponse { MediaSources = [new MediaSourceInfo { Id = id, MediaStreams = [new MediaStream { Type = MediaStreamType.Video, Index = 0 }] }] };
        await RunResult(filter, new ObjectResult(answer));

        var image = Assert.Single(answer.MediaSources[0].MediaStreams, s => s.Type == MediaStreamType.Subtitle);
        Assert.Equal((4, SubtitleDeliveryMethod.Encode), (image.Index, image.DeliveryMethod));

        var text = Play(subtitle: 3);
        await Run(filter, text);
        Assert.Equal(id, SourceOf(text));

        var picture = Play(subtitle: 4);
        await Run(filter, picture);
        Assert.Null(SourceOf(picture));
        Assert.Null(film.Conversions.Find(id));
    }

    /// <summary>The body a player posts, whose real type belongs to Jellyfin's own API.</summary>
    /// <param name="DeviceProfile">What the player plays.</param>
    /// <param name="EnableTranscoding">Whether it takes a stream that was changed.</param>
    /// <param name="SubtitleStreamIndex">The subtitle the user picked.</param>
    private sealed record Posted(object? DeviceProfile, bool? EnableTranscoding, int? SubtitleStreamIndex);
}
