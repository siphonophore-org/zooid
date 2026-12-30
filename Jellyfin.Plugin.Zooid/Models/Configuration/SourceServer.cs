using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Models.Configuration;

/// <summary>
/// One server entry. Its place in <see cref="Jellyfin.Plugin.Zooid.Configuration.PluginConfiguration.Servers"/> is its Rank, so an earlier entry wins when two offer the same item.
/// </summary>
public class SourceServer
{
    /// <summary>
    /// Gets or sets the stable key of this entry, carried on every sync table row that came from it so a reorder or rename never orphans rows.
    /// </summary>
    public string Key { get; set; } = NewKey();

    /// <summary>Gets or sets the name an administrator gave the entry. It falls back to the server's reported name, then its Server URL.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the Server URL this server connects to.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether the Server URL may be a loopback, private, or unique local address.
    /// Cloud metadata and link local ranges are always refused.
    /// </summary>
    public bool AllowPrivateNetwork { get; set; } = true;

    /// <summary>Gets or sets the peer's reported server name.</summary>
    public string ServerName { get; set; } = string.Empty;

    /// <summary>Gets or sets the Direction changes travel between this server and that one.</summary>
    public ServerMode Mode { get; set; } = ServerMode.Pull;

    /// <summary>Gets or sets a value indicating whether the entry takes part in any sync.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether that server may stream this server's files for its links, which is off until an administrator allows it.
    /// </summary>
    public bool AllowLinking { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether that server may stream links for its clients that send no token,
    /// matched to a signed-in play by its play session. Off until an administrator allows it.
    /// </summary>
    public bool LinkCompatibility { get; set; }

    /// <summary>Gets or sets the most link streams that server may hold at once, or 0 for no limit.</summary>
    public int LinkMaxStreams { get; set; }

    /// <summary>
    /// Gets or sets the most link streams this server takes from that server at once, or 0 for no limit.
    /// </summary>
    public int LinkTakeMaxStreams { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a file above the Plays as user's remote bitrate limit is refused,
    /// since a link streams the file as it is.
    /// </summary>
    public bool LinkHonorBitrateLimit { get; set; }

    /// <summary>
    /// Gets or sets the most each link stream to that server is sent at, in megabits per second, or 0
    /// for no limit.
    /// </summary>
    public int LinkStreamSpeedMbps { get; set; }

    /// <summary>
    /// Gets or sets the most each link stream is sent at during the bandwidth schedule's hours, in megabits per second, or 0 for no limit.
    /// </summary>
    public int LinkScheduledStreamSpeedMbps { get; set; }

    /// <summary>Reads the most each link stream to that server is sent at, in bytes per second, or 0 for no limit.</summary>
    /// <param name="scheduled">Whether the bandwidth schedule's hours apply at this moment.</param>
    /// <returns>The rate in bytes per second.</returns>
    public long GetLinkStreamSpeedBytes(bool scheduled)
        => RateUtilities.MbpsToBytesPerSecond(scheduled ? LinkScheduledStreamSpeedMbps : LinkStreamSpeedMbps);

    /// <summary>Gets or sets the library mappings between that server and this one.</summary>
    public List<LibraryMapping> LibraryMappings { get; set; } = new();

    /// <summary>Gets or sets the other server's identity, set when the two connect.</summary>
    public ConnectionIdentity? Identity { get; set; }

    /// <summary>Gets or sets more addresses for the server, tried in order after <see cref="Url"/>.</summary>
    public List<AlternativeUrl> AlternativeUrls { get; set; } = new();

    /// <summary>Gets or sets the addresses or ranges the server may call from. Empty means anywhere.</summary>
    public List<string> AddressLock { get; set; } = new();

    /// <summary>Gets or sets how this server rates that one as a reader.</summary>
    public ReaderRating ReaderRating { get; set; } = ReaderRating.Medium;

    /// <summary>Gets or sets the local user this connection's plays and downloads show under. Empty uses the plugin's user.</summary>
    public string PlaysAsUserId { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the IDs of this server's libraries the other may map. While <see cref="OfferDefaultLibraries"/> is on,
    /// each save copies the plugin's default offered libraries here.
    /// </summary>
    public List<string> OfferedLibraryIds { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether the connection is offered the plugin's default libraries instead of its own list.</summary>
    public bool OfferDefaultLibraries { get; set; }

    /// <summary>Gets or sets a value indicating whether the connection carries Content.</summary>
    public bool SyncContent { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the connection carries Metadata.</summary>
    public bool SyncMetadata { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether the connection carries People.</summary>
    public bool SyncPeople { get; set; } = true;

    /// <summary>
    /// Gets or sets the IDs of this server's users whose history that server may read and change. Empty, as it starts, offers nobody.
    /// </summary>
    public List<string> HistoryUserIds { get; set; } = new();

    /// <summary>Gets or sets the users that server offers whose history is synced with a user here.</summary>
    public List<HistoryMatch> HistoryMatches { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether that server names this one as its manager, as it last said.</summary>
    public bool ManagedHere { get; set; }

    /// <summary>
    /// Checks whether the connection carries one sync type, which its scans, hints, and interest all follow.
    /// </summary>
    /// <param name="kind">The sync type.</param>
    /// <returns><c>true</c> when its switch is on.</returns>
    public bool Takes(Models.Queue.HintKind kind) => kind switch
    {
        Models.Queue.HintKind.Content => SyncContent,
        Models.Queue.HintKind.Metadata => SyncMetadata,
        Models.Queue.HintKind.People => SyncPeople,
        _ => false
    };

    /// <summary>Gets the other server's ID, or an empty string before the two connect.</summary>
    [XmlIgnore]
    [JsonIgnore]
    public string PeerId => Identity?.ServerId ?? string.Empty;

    /// <summary>Gets the name shown in logs and the dashboard.</summary>
    [XmlIgnore]
    [JsonIgnore]
    public string DisplayName
        => !string.IsNullOrWhiteSpace(Name) ? Name
            : !string.IsNullOrWhiteSpace(ServerName) ? ServerName
            : Url;

    /// <summary>Gets a value indicating whether the entry has enough to connect.</summary>
    [XmlIgnore]
    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(Url) && Identity?.Accepted == true;

    /// <summary>Gets a value indicating whether this server scans the peer on a schedule.</summary>
    [XmlIgnore]
    [JsonIgnore]
    public bool Pulls => IsEnabled && IsConfigured && Mode is ServerMode.Pull or ServerMode.Sync;

    /// <summary>Gets a value indicating whether this server sends hints to the peer.</summary>
    [XmlIgnore]
    [JsonIgnore]
    public bool Pushes => IsEnabled && IsConfigured && Mode is ServerMode.Push or ServerMode.Sync;

    /// <summary>Gets a value indicating whether this server both scans the peer and sends hints to it, which history needs on both servers.</summary>
    [XmlIgnore]
    [JsonIgnore]
    public bool Syncs => Pulls && Pushes;

    /// <summary>
    /// Gets a value indicating whether the peer may link to this server's files, which takes Allow linking and a Push or Sync direction.
    /// </summary>
    [XmlIgnore]
    [JsonIgnore]
    public bool OffersLinks => IsEnabled && AllowLinking && Mode is ServerMode.Push or ServerMode.Sync;

    /// <summary>Returns the enabled library mappings of this peer as a fresh list.</summary>
    /// <returns>The enabled mappings.</returns>
    public List<LibraryMapping> GetEnabledLibraryMappings()
        => LibraryMappings?.Where(m => m.IsEnabled).ToList() ?? new List<LibraryMapping>();

    /// <summary>Makes a new entry key.</summary>
    /// <returns>A 32 character hex key.</returns>
    public static string NewKey() => Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
}
