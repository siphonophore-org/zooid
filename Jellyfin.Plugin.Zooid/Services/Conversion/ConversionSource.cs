using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;
using Remote = Jellyfin.Sdk.Generated.Models;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>A file that can be converted, as Jellyfin knows it.</summary>
/// <param name="ItemId">The item the file belongs to.</param>
/// <param name="Path">The file's path.</param>
/// <param name="IsAudio">Whether the file is music or an audiobook.</param>
/// <param name="Streams">The streams inside the file, with the index ffmpeg knows each by.</param>
/// <param name="Size">The file's size in bytes.</param>
/// <param name="RunTime">How long the file plays, or zero when that is not known.</param>
public sealed record ConversionSource(Guid ItemId, string Path, bool IsAudio, IReadOnlyList<MediaStream> Streams, long Size, TimeSpan RunTime)
{
    /// <summary>Describes an item's file to the converter.</summary>
    /// <param name="item">The item.</param>
    /// <returns>The file, or null for an item with no plain media file.</returns>
    public static ConversionSource? Of(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (string.IsNullOrEmpty(item.Path) || !File.Exists(item.Path) || item.IsShortcut
            || item is not (Video { VideoType: VideoType.VideoFile } or Audio))
        {
            return null;
        }

        var streams = item.GetMediaStreams().Where(s => !s.IsExternal).ToList();
        return new ConversionSource(item.Id, item.Path, item is Audio, streams, new FileInfo(item.Path).Length, TimeSpan.FromTicks(item.RunTimeTicks ?? 0));
    }

    /// <summary>Describes an item's file on another server, as that server lists it.</summary>
    /// <param name="item">The item, read with its media sources.</param>
    /// <returns>The file, or null when the server does not say what is inside it.</returns>
    public static ConversionSource? Of(Remote.BaseItemDto? item)
    {
        var id = item?.Id?.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
        var file = item?.MediaSources?.Find(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? item?.MediaSources?.FirstOrDefault();
        var path = file?.Path ?? item?.Path;
        if (file?.MediaStreams is not { Count: > 0 } streams || string.IsNullOrEmpty(path))
        {
            return null;
        }

        return new ConversionSource(
            item!.Id ?? Guid.Empty,
            path,
            item.Type is Remote.BaseItemDto_Type.Audio or Remote.BaseItemDto_Type.AudioBook,
            streams.Where(s => s.IsExternal != true).Select(StreamOf).ToList(),
            file.Size ?? 0,
            TimeSpan.FromTicks(file.RunTimeTicks ?? item.RunTimeTicks ?? 0));
    }

    /// <summary>Copies what decides whether a stream fits a profile.</summary>
    private static MediaStream StreamOf(Remote.MediaStream stream) => new()
    {
        Type = Enum.TryParse<MediaStreamType>(stream.Type?.ToString(), out var type) ? type : MediaStreamType.Data,
        Index = stream.Index ?? 0,
        IsDefault = stream.IsDefault == true,
        Codec = stream.Codec,
        Profile = stream.Profile,
        BitRate = stream.BitRate,
        BitDepth = stream.BitDepth,
        PixelFormat = stream.PixelFormat,
        IsInterlaced = stream.IsInterlaced == true,
        Width = stream.Width,
        Height = stream.Height,
        Channels = stream.Channels,
        ColorTransfer = stream.ColorTransfer,
        ColorPrimaries = stream.ColorPrimaries,
        ColorSpace = stream.ColorSpace,
        DvProfile = stream.DvProfile,
        DvBlSignalCompatibilityId = stream.DvBlSignalCompatibilityId,
        RpuPresentFlag = stream.RpuPresentFlag,
        ElPresentFlag = stream.ElPresentFlag,
        BlPresentFlag = stream.BlPresentFlag,
        Hdr10PlusPresentFlag = stream.Hdr10PlusPresentFlag
    };
}
