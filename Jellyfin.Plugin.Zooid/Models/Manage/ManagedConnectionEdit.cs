using System.Collections.Generic;
using Jellyfin.Plugin.Zooid.Models.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Manage;

/// <summary>A manager's edit of one of a managed server's connections, as the connection editor reads it.</summary>
public sealed class ManagedConnectionEdit
{
    /// <summary>Gets or sets the connection's name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the connection is on.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Gets or sets the connection's direction.</summary>
    public ServerMode Mode { get; set; } = ServerMode.Pull;

    /// <summary>Gets or sets a value indicating whether Content syncs from it.</summary>
    public bool SyncContent { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether Metadata syncs from it.</summary>
    public bool SyncMetadata { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether People sync from it.</summary>
    public bool SyncPeople { get; set; } = true;

    /// <summary>Gets or sets the rating the managed server gives it as a reader.</summary>
    public ReaderRating ReaderRating { get; set; } = ReaderRating.Medium;

    /// <summary>Gets or sets its Plays as user on the managed server, or empty for the default.</summary>
    public string PlaysAsUserId { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether it takes the default offered libraries.</summary>
    public bool OfferDefaultLibraries { get; set; }

    /// <summary>Gets or sets the libraries offered to it.</summary>
    public List<string> OfferedLibraryIds { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether it may link to the managed server's files.</summary>
    public bool AllowLinking { get; set; }

    /// <summary>Gets or sets a value indicating whether its links may stream for its clients that send no token.</summary>
    public bool LinkCompatibility { get; set; }

    /// <summary>Gets or sets its link streams at once.</summary>
    public int LinkMaxStreams { get; set; }

    /// <summary>Gets or sets a value indicating whether its links keep to its Plays as user's remote bitrate limit.</summary>
    public bool LinkHonorBitrateLimit { get; set; }

    /// <summary>Gets or sets its link speed, in Mbps.</summary>
    public int LinkStreamSpeedMbps { get; set; }

    /// <summary>Gets or sets its scheduled link speed, in Mbps.</summary>
    public int LinkScheduledStreamSpeedMbps { get; set; }

    /// <summary>Gets or sets its Server URL.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether its Server URL may be a private address.</summary>
    public bool AllowPrivateNetwork { get; set; } = true;

    /// <summary>Gets or sets its other addresses.</summary>
    public List<AlternativeUrl> AlternativeUrls { get; set; } = new();

    /// <summary>Gets or sets the addresses it may call from.</summary>
    public List<string> AddressLock { get; set; } = new();

    /// <summary>Gets or sets its library mappings, or null to keep the ones it has.</summary>
    public List<LibraryMapping>? LibraryMappings { get; set; }

    /// <summary>Gets or sets its place among the connections, 1 first.</summary>
    public int Rank { get; set; } = 1;
}
