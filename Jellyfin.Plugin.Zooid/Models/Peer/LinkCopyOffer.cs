using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using MediaBrowser.Model.Entities;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>A converted copy a server holds of the file it was asked about, which the caller may stream in its place.</summary>
public class LinkCopyOffer
{
    /// <summary>Gets or sets the copy's item on the server.</summary>
    public string ItemId { get; set; } = string.Empty;

    /// <summary>Gets or sets the copy's size.</summary>
    public long Size { get; set; }

    /// <summary>Gets or sets how the copy was made.</summary>
    public ConversionRecord? Conversion { get; set; }

    /// <summary>Gets or sets the file's extension, with its dot.</summary>
    public string Extension { get; set; } = string.Empty;

    /// <summary>Gets or sets how long the video plays.</summary>
    public long RunTimeTicks { get; set; }

    /// <summary>Gets or sets its video and sound tracks, which come first in the file and in this order.</summary>
    public List<MediaStream> Streams { get; set; } = new();
}
