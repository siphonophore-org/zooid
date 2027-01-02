using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Services.Conversion;

/// <summary>How one video is converted while it is streamed.</summary>
/// <param name="Tracks">The ffmpeg arguments of each track, the video first.</param>
/// <param name="Streams">What each track is once it is converted, in the same order.</param>
public sealed record StreamPlan(IReadOnlyList<IReadOnlyList<string>> Tracks, IReadOnlyList<MediaStream> Streams)
{
    /// <summary>Gets the video track's arguments on video hardware, or null when this server has none that can do it.</summary>
    public HardwareAttempt? Hardware { get; init; }
}
