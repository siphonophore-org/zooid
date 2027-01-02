using System;
using System.Linq;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tests.Fakes;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Xunit;

namespace Jellyfin.Plugin.Zooid.Tests.Services.Links;

/// <summary>The media source Jellyfin plays a converted stream from.</summary>
public sealed class LinkConvertedSourceTests
{
    private static LinkConversion Opened()
    {
        var film = new ConvertedLink();
        return new LinkConversion("id", film.Link, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new LinkRoute("a", "x"), film.Stream);
    }

    private static MediaStream Held(MediaStreamType type, int index, string codec, bool external = false) => new() { Type = type, Index = index, Codec = codec, IsExternal = external };

    /// <summary>
    /// The original's tracks are numbered after an external subtitle, and it has text and picture subtitles.
    /// True: the sound a player picks keeps its number, text subtitles stay, and picture subtitles are left out.
    /// False: a viewer would hear another language or pick a subtitle that never shows.
    /// </summary>
    [Fact]
    public void Build_KeepsTheNumbersPlayersKnow()
    {
        var original = new MediaSourceInfo
        {
            Name = "Film",
            DefaultAudioStreamIndex = 3,
            MediaStreams = [Held(MediaStreamType.Subtitle, 0, "subrip", true), Held(MediaStreamType.Video, 1, "hevc"), Held(MediaStreamType.Audio, 2, "dts"), Held(MediaStreamType.Audio, 3, "truehd"), Held(MediaStreamType.Subtitle, 4, "subrip"), Held(MediaStreamType.Subtitle, 5, "pgssub")]
        };

        var source = LinkConvertedSource.Build(Opened(), original, "http://here/main.mpd");

        Assert.Equal(new[] { ("h264", 1), ("aac", 2), ("aac", 3), ("subrip", 0), ("subrip", 4) }, source.MediaStreams.Select(s => (s.Codec!, s.Index)));
        Assert.Equal(3, source.DefaultAudioStreamIndex);
    }

    /// <summary>
    /// The source describes its stream to Jellyfin.
    /// True: it is always repackaged, has no size, and names no path the other server sent.
    /// False: a player would be sent the loopback address, or a size that matches no file.
    /// </summary>
    [Fact]
    public void Build_IsNeverPlayedDirectly()
    {
        var source = LinkConvertedSource.Build(Opened(), null, "http://here/main.mpd");

        Assert.Equal((false, false, true, "dash", (long?)null), (source.SupportsDirectPlay, source.SupportsDirectStream, source.SupportsTranscoding, source.Container, source.Size));
        Assert.All(source.MediaStreams, s => Assert.Null(s.Path));
        Assert.Equal(TimeSpan.FromMinutes(90).Ticks, source.RunTimeTicks);
    }

    /// <summary>
    /// The stream is a copy another server holds.
    /// True: Jellyfin is told the copy's own container.
    /// False: ffmpeg would read a file as a list of parts.
    /// </summary>
    [Fact]
    public void Build_Copy_HasItsOwnContainer()
    {
        var opened = Opened();

        Assert.Equal("mkv", LinkConvertedSource.Build(opened with { Copy = opened.Link with { CopiedPath = "/media/Film.mkv" } }, null, "http://here/file").Container);
    }
}
