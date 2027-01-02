using System.Collections.Generic;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Models.Conversion;

/// <summary>What a source answers when it is asked to stream a video in another format.</summary>
public sealed class ConvertedStreamAnswer
{
    /// <summary>Gets or sets the converted stream's ID, or null when the original is streamed.</summary>
    public string? StreamId { get; set; }

    /// <summary>Gets or sets a value indicating whether the original plays because it is in the format already. No other server needs asking then.</summary>
    public bool Fits { get; set; }

    /// <summary>Gets or sets how long the video plays.</summary>
    public long RunTimeTicks { get; set; }

    /// <summary>Gets or sets the tracks of the converted stream, the video first.</summary>
    public List<MediaStream> Streams { get; set; } = new();
}
