using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Audio;
using MediaBrowser.Model.Entities;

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
}
