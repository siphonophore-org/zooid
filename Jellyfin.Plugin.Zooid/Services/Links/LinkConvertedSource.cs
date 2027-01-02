using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.MediaInfo;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// Gives Jellyfin a media source for each converted stream that is open, which it repackages for any player.
/// <see cref="LinkPlaybackFilter"/> has the user's requests name it in place of the link.
/// </summary>
public sealed class LinkConvertedSource : IMediaSourceProvider
{
    private readonly LinkConversions _conversions;
    private readonly LinkFiles _files;

    /// <summary>Initializes a new instance of the <see cref="LinkConvertedSource"/> class.</summary>
    /// <param name="conversions">The converted streams that are open.</param>
    /// <param name="files">Builds the address a stream is read at.</param>
    public LinkConvertedSource(LinkConversions conversions, LinkFiles files)
    {
        ArgumentNullException.ThrowIfNull(conversions);
        ArgumentNullException.ThrowIfNull(files);
        _conversions = conversions;
        _files = files;
    }

    /// <inheritdoc />
    public Task<IEnumerable<MediaSourceInfo>> GetMediaSources(BaseItem item, CancellationToken cancellationToken)
    {
        if (item is not Video video || _conversions.ForItem(item.Id) is not { Count: > 0 } open)
        {
            return Task.FromResult(Enumerable.Empty<MediaSourceInfo>());
        }

        var originals = video.GetMediaSources(false);
        return Task.FromResult<IEnumerable<MediaSourceInfo>>(open
            .Select(c => Build(c, originals.FirstOrDefault(s => string.Equals(s.Id, c.VersionId.ToString("N", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)), _files.ConvertedUrlFor(c.Link.LinkId, c.Id, c.Copy is not null)))
            .ToList());
    }

    /// <summary>Describes a converted stream as a media source.</summary>
    /// <param name="conversion">The stream.</param>
    /// <param name="original">The link's own media source, which names the tracks and holds the subtitles, or null.</param>
    /// <param name="address">Where the stream is read.</param>
    /// <returns>The media source.</returns>
    public static MediaSourceInfo Build(LinkConversion conversion, MediaSourceInfo? original, string address)
    {
        ArgumentNullException.ThrowIfNull(conversion);
        var held = original?.MediaStreams ?? new List<MediaStream>();
        var sounds = held.Where(s => s.Type == MediaStreamType.Audio && !s.IsExternal).ToList();
        var tracks = conversion.Stream.Streams.Select(Copy).ToList();
        var converted = tracks.Where(s => s.Type == MediaStreamType.Audio).ToList();

        // Each track keeps the number the player knows it by. Jellyfin finds it in the stream by its place in this list.
        if (held.FirstOrDefault(s => s.Type == MediaStreamType.Video) is { } picture && sounds.Count == converted.Count)
        {
            tracks.First(s => s.Type == MediaStreamType.Video).Index = picture.Index;
            for (var i = 0; i < converted.Count; i++)
            {
                converted[i].Index = sounds[i].Index;
            }

            // Text subtitles and files beside the link are read on their own. Image subtitles are inside the original only, which plays when one is picked.
            tracks.AddRange(held.Where(s => s.IsExternal || (s.Type == MediaStreamType.Subtitle && s.IsTextSubtitleStream)));
        }

        return new MediaSourceInfo
        {
            Id = conversion.Id,
            Name = original?.Name,
            Path = address,
            Protocol = MediaProtocol.Http,
            IsRemote = false,
            Container = conversion.Copy is null ? "dash" : Path.GetExtension(conversion.Copy.CopiedPath).TrimStart('.'),
            VideoType = VideoType.VideoFile,
            RunTimeTicks = conversion.Stream.RunTimeTicks,
            Bitrate = tracks.Where(s => !s.IsExternal).Sum(s => s.BitRate ?? 0) is > 0 and var bits ? bits : null,
            MediaStreams = tracks,
            MediaAttachments = original?.MediaAttachments ?? Array.Empty<MediaAttachment>(),
            DefaultAudioStreamIndex = original?.DefaultAudioStreamIndex,
            DefaultSubtitleStreamIndex = original?.DefaultSubtitleStreamIndex,
            SupportsDirectPlay = false,
            SupportsDirectStream = false,
            SupportsTranscoding = true,
            SupportsProbing = false
        };
    }

    /// <inheritdoc />
    public Task<ILiveStream> OpenMediaSource(string openToken, List<ILiveStream> currentLiveStreams, CancellationToken cancellationToken)
        => throw new NotSupportedException("A converted stream is read at its address and is never opened as a live stream.");

    /// <summary>Copies a track, so a number given for one request never changes another's. Paths another server names are dropped.</summary>
    private static MediaStream Copy(MediaStream from) => new()
    {
        Type = from.Type,
        Index = from.Index,
        Codec = from.Codec,
        Profile = from.Profile,
        Level = from.Level,
        Width = from.Width,
        Height = from.Height,
        AspectRatio = from.AspectRatio,
        AverageFrameRate = from.AverageFrameRate,
        RealFrameRate = from.RealFrameRate,
        BitDepth = from.BitDepth,
        PixelFormat = from.PixelFormat,
        BitRate = from.BitRate,
        ColorTransfer = from.ColorTransfer,
        ColorPrimaries = from.ColorPrimaries,
        ColorSpace = from.ColorSpace,
        IsAVC = from.IsAVC,
        Channels = from.Channels,
        ChannelLayout = from.ChannelLayout,
        SampleRate = from.SampleRate,
        Language = from.Language,
        Title = from.Title,
        IsDefault = from.IsDefault,
        IsForced = from.IsForced
    };
}
