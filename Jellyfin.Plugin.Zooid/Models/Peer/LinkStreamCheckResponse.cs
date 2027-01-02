using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>The source's answer to a <see cref="LinkStreamCheckRequest"/>.</summary>
public class LinkStreamCheckResponse
{
    /// <summary>Gets or sets a value indicating whether the stream is allowed.</summary>
    public bool Allowed { get; set; }

    /// <summary>Gets or sets why it is refused, worded for the person trying to play.</summary>
    public string? Reason { get; set; }

    /// <summary>Gets or sets the source's id of the item, when allowed.</summary>
    public string? ItemId { get; set; }

    /// <summary>Gets or sets the file's size in bytes, when allowed, so the asking server can tell it is the same file.</summary>
    public long Size { get; set; }

    /// <summary>Gets or sets how many link streams this server is running for the caller.</summary>
    public int StreamsInUse { get; set; }

    /// <summary>Gets or sets the most link streams this server runs for the caller at once, or 0 for no limit.</summary>
    public int StreamLimit { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a download was asked for and checked. A source that leaves it
    /// <c>false</c> did not check download permission, so the asking server refuses the download.
    /// </summary>
    public bool DownloadAllowed { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the caller may stream for its clients that send no token. A source
    /// that leaves it <c>false</c> did not allow it.
    /// </summary>
    public bool Compatibility { get; set; }

    /// <summary>Gets or sets how this server rates the caller as a reader.</summary>
    public ReaderRating ReaderRating { get; set; } = ReaderRating.Medium;

    /// <summary>Gets or sets how busy this server is.</summary>
    public PeerLoad? Load { get; set; }

    /// <summary>Gets or sets the Mbps the file plays at, or 0 when that is not known.</summary>
    public int FileMbps { get; set; }

    /// <summary>Gets or sets a value indicating whether this server converts videos while they play.</summary>
    public bool ConvertsStreams { get; set; }

    /// <summary>
    /// Gets or sets a converted copy this server holds of the file named by path, or null. It stands beside a refusal, so a caller never takes the copy for the file itself.
    /// </summary>
    public LinkCopyOffer? Copy { get; set; }
}
