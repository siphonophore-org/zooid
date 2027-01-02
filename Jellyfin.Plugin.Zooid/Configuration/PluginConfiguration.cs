using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json.Serialization;
using System.Xml.Serialization;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Conversion;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Zooid.Configuration;

/// <summary>
/// The settings of the Zooid plugin.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>
    /// Gets or sets the server entries in Rank order. The first wins when two offer the same item, and each later one adds only what the earlier lack.
    /// </summary>
    public List<SourceServer> Servers { get; set; } = new();

    /// <summary>Gets or sets what this server is for.</summary>
    public ServerRole Role { get; set; } = ServerRole.Server;

    /// <summary>Gets or sets the local user every connection's plays and downloads show under, unless a connection names its own.</summary>
    public string PlaysAsUserId { get; set; } = string.Empty;

    /// <summary>Gets or sets the IDs of this server's libraries offered to every connection that takes the default.</summary>
    public List<string> DefaultOfferedLibraryIds { get; set; } = new();

    /// <summary>Gets or sets the ID of the one connection that decides for this server, or empty for none.</summary>
    public string ManagerServerId { get; set; } = string.Empty;

    /// <summary>Gets or sets the server IDs this server refuses.</summary>
    public List<string> BlockedServerIds { get; set; } = new();

    /// <summary>Gets or sets the addresses other servers reach this one at, the main one first. Join codes and introductions carry them.</summary>
    public List<string> OwnUrls { get; set; } = new();

    /// <summary>Gets or sets a value indicating whether Content sync is on.</summary>
    public bool EnableContentSync { get; set; }

    /// <summary>Gets or sets the folder files download into before they move to their library. Empty uses a folder under Jellyfin's cache path.</summary>
    public string? TempDownloadPath { get; set; }

    /// <summary>Gets or sets a value indicating whether subtitles and other companion files download with a file.</summary>
    public bool IncludeCompanionFiles { get; set; } = true;

    /// <summary>
    /// Whether a link takes the chapter images and trickplay tiles its source made. Jellyfin makes
    /// neither for a .strm, so without this a link has none.
    /// </summary>
    public bool TakeLinkImagesFromSource { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether this plugin streams a link's direct play from the source for the user who asked.
    /// When off, Jellyfin reads the link's own address, which cannot tell two viewers of one link apart.
    /// </summary>
    public bool StreamLinksDirectly { get; set; } = true;

    /// <summary>
    /// Gets or sets whether links play for clients that send no token, matched to a signed-in play by its play session.
    /// </summary>
    public LinkCompatibilityMode LinkCompatibility { get; set; } = LinkCompatibilityMode.Disabled;

    /// <summary>
    /// The most links this server streams from other servers at once, across all of them, or 0 for no
    /// limit. A link that plays from the link cache streams from nobody and is not counted.
    /// </summary>
    public int LinkMaxStreamsTotal { get; set; }

    /// <summary>
    /// Gets or sets how the link cache is sized.
    /// </summary>
    public LinkCacheSizing LinkCacheSizing { get; set; } = Models.ContentSync.Configuration.LinkCacheSizing.Off;

    /// <summary>
    /// The most disk the link cache may use, in gigabytes, when it is held to a fixed amount. At 0 a
    /// cache that is on uses all the room there is.
    /// </summary>
    public int LinkCacheSizeGb { get; set; }

    /// <summary>The share of the room on the cache's disk the cache may use, when it is held to a share.</summary>
    public int LinkCachePercent { get; set; } = 50;

    /// <summary>Gets a value indicating whether the link cache is on.</summary>
    [System.Xml.Serialization.XmlIgnore]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool LinkCacheOn => LinkCacheSizing != Models.ContentSync.Configuration.LinkCacheSizing.Off;

    /// <summary>
    /// Where cached files are kept. Empty keeps them under Jellyfin's cache folder.
    /// </summary>
    public string LinkCachePath { get; set; } = string.Empty;

    /// <summary>
    /// How many days a cached file is kept after it was last played, or after it was cached when it
    /// was never played. 0 keeps files until the space is needed.
    /// </summary>
    public int LinkCacheRetentionDays { get; set; } = 30;

    /// <summary>
    /// How many episodes after the one a user is watching are cached ahead of them. 0 caches none ahead.
    /// </summary>
    public int LinkCachePreCacheEpisodes { get; set; } = 2;

    /// <summary>Which cached file is dropped first when the cache is full.</summary>
    public CacheRemovalOrder LinkCacheRemovalOrder { get; set; } = CacheRemovalOrder.LastPlayed;

    /// <summary>
    /// Reads the most disk the link cache may use, in bytes, or 0 when the cache is off.
    /// The room on the cache's disk is what the cache holds plus what is free, less the free space always kept.
    /// </summary>
    /// <param name="usedBytes">The bytes the cache holds.</param>
    /// <param name="freeBytes">The free space on the cache's disk.</param>
    /// <returns>The limit in bytes.</returns>
    public long GetLinkCacheLimitBytes(long usedBytes, long freeBytes)
    {
        var room = Math.Max(0, usedBytes) + Math.Max(0, freeBytes - (Math.Max(0, MinimumFreeDiskSpaceGb) * ByteSize.Gigabyte));
        return LinkCacheSizing switch
        {
            Models.ContentSync.Configuration.LinkCacheSizing.Off => 0,
            Models.ContentSync.Configuration.LinkCacheSizing.Fixed => LinkCacheSizeGb * ByteSize.Gigabyte,
            Models.ContentSync.Configuration.LinkCacheSizing.Percent => (long)(room * (Math.Clamp(LinkCachePercent, 1, 100) / 100.0)),
            _ => room
        };
    }

    /// <summary>
    /// Gets or sets the most of the link cache's Cache size the pool cache may use, in percent. At 0 the pool cache is off.
    /// </summary>
    public int PoolSharePercent { get; set; }

    /// <summary>Gets or sets how many holders each title should have across the known depots, clamped 1 to 5.</summary>
    public int HoldersPerTitle { get; set; } = 2;

    /// <summary>Gets or sets the most pool fills may use, in Mbps. 0 is no limit, and the download speed and its schedule still apply.</summary>
    public int PoolFillSpeedMbps { get; set; }

    /// <summary>
    /// Gets or sets the most pool fills and pool serving may move together each month, in gigabytes. 0 is no limit. The count starts again on the 1st.
    /// </summary>
    public int MonthlyDataGb { get; set; }

    /// <summary>Gets or sets the most files one Fill pool cache run adds, replacements included. 0 is no limit.</summary>
    public int PoolFilesPerRun { get; set; } = 25;

    /// <summary>Gets or sets the most one Fill pool cache run adds, replacements included, in gigabytes. 0 is no limit.</summary>
    public int PoolGbPerRun { get; set; } = 100;

    /// <summary>Gets or sets the marker written into the pool cache's folder when it was set up, which ties the pool to its drive. It is never shown.</summary>
    public string PoolMarker { get; set; } = string.Empty;

    /// <summary>Gets a value indicating whether this server is a holder: it has a pool share and a link cache for it to share, whatever its role.</summary>
    [System.Xml.Serialization.XmlIgnore]
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsHolder => PoolSharePercent > 0 && LinkCacheOn;

    /// <summary>Reads the pool fill speed limit that applies now, the lower of Pool fill speed and the download speed for this hour.</summary>
    /// <param name="currentHour">The local hour, 0 to 23.</param>
    /// <returns>The speed in bytes per second, or 0 for no limit.</returns>
    public long GetPoolFillSpeedBytes(int currentHour)
    {
        var pool = RateUtilities.MbpsToBytesPerSecond(PoolFillSpeedMbps);
        var download = GetEffectiveDownloadSpeedBytes(currentHour);
        return pool <= 0 ? download : download <= 0 ? pool : Math.Min(pool, download);
    }

    /// <summary>Gets or sets how many files download at once, clamped 1 to 10.</summary>
    public int MaxConcurrentDownloads { get; set; } = 2;

    /// <summary>Gets or sets a value indicating whether this server converts files for the servers that copy from it.</summary>
    public bool ConvertDownloads { get; set; }

    /// <summary>Gets or sets the most gigabytes of converted files kept until they are downloaded, clamped 1 to 100,000.</summary>
    public int ConvertedStorageGb { get; set; } = 100;

    /// <summary>Gets or sets the most videos converted at once while other servers stream them, or 0 to stream only originals.</summary>
    public int ConvertMaxStreams { get; set; } = 2;

    /// <summary>Gets or sets what this server asks its sources to convert.</summary>
    public ConversionUse ConversionUse { get; set; } = ConversionUse.Downloads;

    /// <summary>Gets or sets which file is taken when no server has or makes the wanted format.</summary>
    public Models.Sources.SourceFallback ConversionFallback { get; set; } = Models.Sources.SourceFallback.Closest;

    /// <summary>Gets or sets the containers videos may have. An empty list takes every one, as in each list below.</summary>
    public List<ConversionContainer> ConversionContainers { get; set; } = new();

    /// <summary>Gets or sets the container any other becomes, MP4 or MKV.</summary>
    public ConversionContainer ConversionContainer { get; set; } = ConversionContainer.Mp4;

    /// <summary>Gets or sets the video codecs videos may have.</summary>
    public List<ConversionVideoCodec> ConversionVideoCodecs { get; set; } = new();

    /// <summary>Gets or sets the video codec any other becomes, AVC, HEVC, or AV1.</summary>
    public ConversionVideoCodec ConversionVideoCodec { get; set; } = ConversionVideoCodec.Hevc;

    /// <summary>Gets or sets the kinds of HDR videos may have. Any other becomes SDR.</summary>
    public List<ConversionHdr> ConversionHdr { get; set; } = new();

    /// <summary>Gets or sets the audio codecs videos may have.</summary>
    public List<ConversionAudioCodec> ConversionAudioCodecs { get; set; } = new();

    /// <summary>Gets or sets the audio codec any other becomes.</summary>
    public ConversionAudioCodec ConversionAudioCodec { get; set; } = ConversionAudioCodec.Aac;

    /// <summary>Gets or sets the most audio channels videos may have, clamped 0 to 8. 0 is no limit.</summary>
    public int ConversionMaxChannels { get; set; }

    /// <summary>Gets or sets the most Mbps videos may use, clamped 0 to 1,000. 0 is no limit.</summary>
    public int ConversionMaxBitrateMbps { get; set; }

    /// <summary>Gets or sets the most lines videos may have, clamped 0 to 4,320. 0 is no limit.</summary>
    public int ConversionMaxHeight { get; set; }

    /// <summary>Gets or sets the formats music may have.</summary>
    public List<ConversionMusicFormat> ConversionMusicFormats { get; set; } = new();

    /// <summary>Gets or sets the format any other music becomes.</summary>
    public ConversionMusicFormat ConversionMusicFormat { get; set; } = ConversionMusicFormat.Aac;

    /// <summary>Gets or sets the most kbps lossy music may use, 64 to 512. 0 is no limit.</summary>
    public int ConversionMusicBitrateKbps { get; set; }

    /// <summary>
    /// Gets or sets the most all downloads to this server together may use, in Mbps. 0 is no limit.
    /// </summary>
    public int MaxDownloadSpeed { get; set; } = 0;

    /// <summary>
    /// Reads the download speed limit in bytes per second.
    /// </summary>
    /// <returns>The speed in bytes per second, or 0 for no limit.</returns>
    public long GetMaxDownloadSpeedBytes() => RateUtilities.MbpsToBytesPerSecond(MaxDownloadSpeed);

    /// <summary>
    /// Reads the scheduled download speed limit in bytes per second.
    /// </summary>
    /// <returns>The speed in bytes per second, or 0 for no limit.</returns>
    public long GetScheduledDownloadSpeedBytes() => RateUtilities.MbpsToBytesPerSecond(ScheduledDownloadSpeed);

    /// <summary>
    /// Reads the download speed limit that applies at this hour, given the bandwidth schedule.
    /// </summary>
    /// <returns>The speed in bytes per second, or 0 for no limit.</returns>
    public long GetEffectiveDownloadSpeedBytes() => GetEffectiveDownloadSpeedBytes(DateTime.Now.Hour);

    /// <summary>
    /// Reads the download speed limit that applies at a given local hour, given the bandwidth schedule.
    /// </summary>
    /// <param name="currentHour">The local hour, 0 to 23.</param>
    /// <returns>The speed in bytes per second, or 0 for no limit.</returns>
    public long GetEffectiveDownloadSpeedBytes(int currentHour)
        => IsInBandwidthSchedule(currentHour) ? GetScheduledDownloadSpeedBytes() : GetMaxDownloadSpeedBytes();

    /// <summary>Whether the bandwidth schedule's hours apply at this hour, which is never the case while scheduling is off.</summary>
    /// <returns><c>true</c> inside the scheduled hours.</returns>
    public bool IsInBandwidthSchedule() => IsInBandwidthSchedule(DateTime.Now.Hour);

    /// <summary>
    /// Whether the bandwidth schedule's hours apply at a given local hour. Downloads and link streams share the schedule.
    /// </summary>
    /// <param name="currentHour">The local hour, 0 to 23.</param>
    /// <returns><c>true</c> inside the scheduled hours.</returns>
    public bool IsInBandwidthSchedule(int currentHour)
    {
        if (!EnableBandwidthScheduling)
        {
            return false;
        }

        // Equal start and end hours mean all day.
        return ScheduledStartHour == ScheduledEndHour
            || (ScheduledStartHour < ScheduledEndHour
                ? currentHour >= ScheduledStartHour && currentHour < ScheduledEndHour
                : currentHour >= ScheduledStartHour || currentHour < ScheduledEndHour);
    }

    /// <summary>
    /// Controls how new content (items on the source that do not exist on this server) is handled.
    /// </summary>
    public ApprovalMode DownloadNewContentMode { get; set; } = ApprovalMode.Enabled;

    /// <summary>
    /// Controls how updated content (items that differ from this server's version) is handled.
    /// </summary>
    public ApprovalMode ReplaceExistingContentMode { get; set; } = ApprovalMode.Enabled;

    /// <summary>Gets or sets what happens to a local file once its item is gone from the source.</summary>
    public MissingContentAction MissingContentAction { get; set; } = Models.ContentSync.Configuration.MissingContentAction.Keep;

    /// <summary>
    /// Gets how a deletion of a removed file is approved, from <see cref="MissingContentAction"/>.
    /// </summary>
    public ApprovalMode DeletionApproval => MissingContentAction switch
    {
        Models.ContentSync.Configuration.MissingContentAction.Delete => ApprovalMode.Enabled,
        Models.ContentSync.Configuration.MissingContentAction.DeleteAfterApproval => ApprovalMode.RequireApproval,
        _ => ApprovalMode.Disabled
    };

    /// <summary>Gets a value indicating whether a removed file is deleted, at once or after approval.</summary>
    public bool DeletesMissing => DeletionApproval != ApprovalMode.Disabled;

    /// <summary>
    /// Re-queue files with size or date mismatches when enabled.
    /// </summary>
    public bool DetectUpdatedFiles { get; set; } = true;

    /// <summary>
    /// Enable time-based bandwidth scheduling with alternate speed.
    /// </summary>
    public bool EnableBandwidthScheduling { get; set; }

    /// <summary>
    /// Hour of day (0-23) when scheduled bandwidth starts.
    /// </summary>
    public int ScheduledStartHour { get; set; } = 0;

    /// <summary>
    /// Hour of day (0-24) when scheduled bandwidth ends.
    /// </summary>
    public int ScheduledEndHour { get; set; } = 6;

    /// <summary>
    /// Gets or sets the download speed during scheduled hours, in Mbps. 0 is no limit.
    /// </summary>
    public int ScheduledDownloadSpeed { get; set; } = 0;

    /// <summary>
    /// Minimum free disk space required before downloads (in GB).
    /// </summary>
    public int MinimumFreeDiskSpaceGb { get; set; } = 10;

    /// <summary>
    /// Gets or sets the time the last Content run ended.
    /// </summary>
    public DateTime? LastSyncEndTime { get; set; }

    /// <summary>
    /// Move deleted/replaced files to a recycling bin instead of permanent deletion.
    /// </summary>
    public bool EnableRecyclingBin { get; set; }

    /// <summary>
    /// Path to the recycling bin directory for soft-deleted files.
    /// </summary>
    public string? RecyclingBinPath { get; set; }

    /// <summary>
    /// Number of days to keep files in the recycling bin before permanent deletion.
    /// </summary>
    public int RecyclingBinRetentionDays { get; set; } = 7;

    /// <summary>
    /// Gets or sets a value indicating whether a folder left empty by a deletion is removed.
    /// </summary>
    public bool RemoveEmptyFoldersOnDelete { get; set; }

    /// <summary>
    /// Maximum number of times to retry failed downloads before giving up.
    /// </summary>
    public int MaxRetryCount { get; set; } = 3;

    /// <summary>
    /// Enable metadata synchronization between servers.
    /// </summary>
    public bool EnableMetadataSync { get; set; }

    /// <summary>
    /// Which server speaks for an item's metadata when several hold the item.
    /// </summary>
    public SyncPrecedence MetadataSyncPrecedence { get; set; } = SyncPrecedence.Newest;

    /// <summary>
    /// Sync core metadata fields (title, overview, ratings, dates, provider IDs).
    /// </summary>
    public bool MetadataSyncMetadata { get; set; } = true;

    /// <summary>
    /// Sync genre assignments from source to local items.
    /// </summary>
    public bool MetadataSyncGenres { get; set; } = true;

    /// <summary>
    /// Sync user-defined tags from source to local items.
    /// </summary>
    public bool MetadataSyncTags { get; set; } = true;

    /// <summary>
    /// Sync studio/production company assignments.
    /// </summary>
    public bool MetadataSyncStudios { get; set; } = true;

    /// <summary>
    /// Sync people associated with items (actors, directors, writers).
    /// Off by default as it can be resource-intensive.
    /// </summary>
    public bool MetadataSyncPeople { get; set; }

    /// <summary>
    /// Sync item images (Primary, Backdrop, Logo, Thumb, etc.).
    /// </summary>
    public bool MetadataSyncImages { get; set; } = true;

    /// <summary>
    /// Sync metadata for folder-type items (Series, Season, Album, Artist, BoxSet).
    /// When enabled, metadata for container items is synced in addition to leaf items.
    /// </summary>
    public bool MetadataSyncFolderItems { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether Zooid answers Jellyfin as a metadata and image provider for items, which also needs <see cref="EnableMetadataSync"/>.
    /// </summary>
    public bool MetadataSyncProvider { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether Zooid answers Jellyfin's media segment scan with each item's segments from the sources, which also needs <see cref="EnableMetadataSync"/>.
    /// </summary>
    public bool MetadataSyncSegmentProvider { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the media segment provider replaces the segments another provider gave a file with the ones copied from a server.
    /// </summary>
    public bool MetadataSyncReplaceSegments { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the media segment provider removes a file's segments when no server it pulls from has any for the same file.
    /// </summary>
    public bool MetadataSyncRemoveSegments { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether overlapping intros copied from a server shrink to the part they share.
    /// </summary>
    public bool MetadataSyncConsolidateIntros { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether overlapping outros copied from a server shrink to the part they share.
    /// </summary>
    public bool MetadataSyncConsolidateOutros { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether overlapping segments of the same type, other than intros and outros, copied from a server join into one that covers both.
    /// </summary>
    public bool MetadataSyncConsolidateOtherSegments { get; set; }

    /// <summary>
    /// Gets or sets the time the last Metadata run ended.
    /// </summary>
    public DateTime? LastMetadataSyncTime { get; set; }

    /// <summary>
    /// Enable people entity synchronization between servers.
    /// Syncs person metadata (biography, provider IDs, images) by matching people by name.
    /// </summary>
    public bool EnablePeopleSync { get; set; }

    /// <summary>
    /// Which server speaks for a person when several know the person.
    /// </summary>
    public SyncPrecedence PeopleSyncPrecedence { get; set; } = SyncPrecedence.Newest;

    /// <summary>
    /// Sync person images (Primary, etc.) from source to local.
    /// </summary>
    public bool PeopleSyncImages { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether Zooid answers Jellyfin as a metadata and image provider for people, which also needs <see cref="EnablePeopleSync"/>.
    /// </summary>
    public bool PeopleSyncProvider { get; set; } = true;

    /// <summary>
    /// Gets or sets the time the last People run ended.
    /// </summary>
    public DateTime? LastPeopleSyncTime { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether history is synced for the users each connection offers and matches. Off, it answers no connection either.
    /// </summary>
    public bool EnableHistorySync { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether history sync carries favorites. Both servers need it on.
    /// </summary>
    public bool HistorySyncFavorites { get; set; }

    /// <summary>
    /// Gets or sets the time the last full History run ended.
    /// </summary>
    public DateTime? LastHistorySyncTime { get; set; }

    /// <summary>
    /// Gets or sets how many items a Metadata or People scan builds at once, and how many item requests a Metadata scan sends to a server at once, clamped 1 to 16.
    /// A higher value ends a scan sooner and uses more CPU here and on the source.
    /// </summary>
    public int RefreshParallelism { get; set; } = 8;

    /// <summary>Gets or sets how many hours pass between full scans, clamped 0 to 720. At 0 every scan is a full scan.</summary>
    public int FullScanIntervalHours { get; set; } = 24;

    /// <summary>
    /// Gets or sets Send changes after, the seconds an object must go untouched before its hint goes out, clamped 1 to 3600.
    /// Every edit to the same object restarts the wait, so several edits send one hint.
    /// </summary>
    public int HintDebounceSeconds { get; set; } = 60;

    /// <summary>
    /// Gets or sets the seconds to wait before sending a change again after a peer failed, clamped 5 to 3600.
    /// Each further failure doubles the wait, up to <see cref="HintRetryMaxMinutes"/>.
    /// </summary>
    public int HintRetrySeconds { get; set; } = 30;

    /// <summary>
    /// Gets or sets the longest wait, in minutes, between attempts to send a change to a peer that cannot be reached, clamped 1 to 1440.
    /// </summary>
    public int HintRetryMaxMinutes { get; set; } = 60;

    /// <summary>
    /// Gets or sets how many times a change is sent to a peer that cannot be reached before it is marked failed, clamped 0 to 1000.
    /// Zero keeps trying for as long as the peer has a server entry.
    /// </summary>
    public int HintMaxRetries { get; set; }

    /// <summary>
    /// Gets or sets how many minutes hints to a peer are paused after it refused this server's key or lacks the plugin, clamped 1 to 1440.
    /// </summary>
    public int HintRefusedRetryMinutes { get; set; } = 15;

    /// <summary>
    /// Gets or sets how many times a change is sent to a peer that keeps refusing before it is marked failed, clamped 0 to 1000.
    /// Zero keeps trying for as long as the peer has a server entry.
    /// </summary>
    public int HintRefusedMaxRetries { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether every scan measures source images again, even those whose tag is unchanged.
    /// It catches an image replaced on the source's disk under the same tag, at the cost of two calls per image.
    /// </summary>
    public bool DeepImageVerification { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether collections a Whitelist lists are mirrored here, each holding the synced copies of the source collection's items.
    /// </summary>
    public bool MirrorSyncedCollections { get; set; } = true;

    /// <summary>
    /// Clamps every setting to its valid range, repairs lists a damaged file left null, and drops server entries that are not connections.
    /// A path that cannot be parsed is dropped, since a throw would fail every save.
    /// </summary>
    public void SanitizeValues()
    {
        // Every connection comes from a join or an introduction, so a saved entry with no identity cannot be reached.
        Servers ??= new List<SourceServer>();
        Servers.RemoveAll(s => s is null || s.Identity is null || string.IsNullOrWhiteSpace(s.Identity.ServerId));

        // A connection that takes the default is offered exactly the default libraries.
        DefaultOfferedLibraryIds = (DefaultOfferedLibraryIds ?? new List<string>()).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var server in Servers.Where(s => s.OfferDefaultLibraries))
        {
            server.OfferedLibraryIds = new List<string>(DefaultOfferedLibraryIds);
        }

        MaxConcurrentDownloads = Math.Clamp(MaxConcurrentDownloads, 1, 10);
        MaxDownloadSpeed = Math.Max(0, MaxDownloadSpeed);
        ConvertMaxStreams = Math.Clamp(ConvertMaxStreams, 0, 20);
        ConvertedStorageGb = Math.Clamp(ConvertedStorageGb, 1, 100_000);
        ConversionContainers = Known(ConversionContainers);
        ConversionVideoCodecs = Known(ConversionVideoCodecs);
        ConversionHdr = Known(ConversionHdr);
        ConversionAudioCodecs = Known(ConversionAudioCodecs);
        ConversionMusicFormats = Known(ConversionMusicFormats);
        ConversionMaxChannels = Math.Clamp(ConversionMaxChannels, 0, 8);
        ConversionMaxBitrateMbps = Math.Clamp(ConversionMaxBitrateMbps, 0, 1000);
        ConversionMaxHeight = ConversionMaxHeight <= 0 ? 0 : Math.Clamp(ConversionMaxHeight, 240, 4320);
        ConversionMusicBitrateKbps = ConversionMusicBitrateKbps <= 0 ? 0 : Math.Clamp(ConversionMusicBitrateKbps, 64, 512);

        LinkCacheSizeGb = Math.Clamp(LinkCacheSizeGb, 0, 1_000_000);

        // A fixed cache with no amount given uses the room there is.
        if (LinkCacheSizing == Models.ContentSync.Configuration.LinkCacheSizing.Fixed && LinkCacheSizeGb == 0)
        {
            LinkCacheSizing = Models.ContentSync.Configuration.LinkCacheSizing.All;
        }

        LinkCachePercent = Math.Clamp(LinkCachePercent, 1, 100);
        LinkMaxStreamsTotal = Math.Clamp(LinkMaxStreamsTotal, 0, 1000);
        LinkCacheRetentionDays = Math.Clamp(LinkCacheRetentionDays, 0, 3650);
        LinkCachePreCacheEpisodes = Math.Clamp(LinkCachePreCacheEpisodes, 0, 50);
        LinkCachePath = (LinkCachePath ?? string.Empty).Trim();
        PoolSharePercent = Math.Clamp(PoolSharePercent, 0, 100);
        HoldersPerTitle = Math.Clamp(HoldersPerTitle, 1, 5);
        PoolFillSpeedMbps = Math.Clamp(PoolFillSpeedMbps, 0, 100_000);
        PoolFilesPerRun = Math.Clamp(PoolFilesPerRun, 0, 100_000);
        PoolGbPerRun = Math.Clamp(PoolGbPerRun, 0, 1_000_000);
        MonthlyDataGb = Math.Clamp(MonthlyDataGb, 0, 1_000_000);
        PoolMarker = (PoolMarker ?? string.Empty).Trim();
        MinimumFreeDiskSpaceGb = Math.Clamp(MinimumFreeDiskSpaceGb, 0, 1000);
        ScheduledStartHour = Math.Clamp(ScheduledStartHour, 0, 23);
        ScheduledEndHour = Math.Clamp(ScheduledEndHour, 0, 24);
        ScheduledDownloadSpeed = Math.Max(0, ScheduledDownloadSpeed);
        RecyclingBinRetentionDays = Math.Clamp(RecyclingBinRetentionDays, 1, 365);
        MaxRetryCount = Math.Clamp(MaxRetryCount, 1, 10);
        RefreshParallelism = Math.Clamp(RefreshParallelism, 1, 16);
        HintDebounceSeconds = Math.Clamp(HintDebounceSeconds, 1, 3600);
        FullScanIntervalHours = Math.Clamp(FullScanIntervalHours, 0, 720);
        HintRetrySeconds = Math.Clamp(HintRetrySeconds, 5, 3600);
        HintRetryMaxMinutes = Math.Clamp(HintRetryMaxMinutes, 1, 1440);
        HintMaxRetries = Math.Clamp(HintMaxRetries, 0, 1000);
        HintRefusedRetryMinutes = Math.Clamp(HintRefusedRetryMinutes, 1, 1440);
        HintRefusedMaxRetries = Math.Clamp(HintRefusedMaxRetries, 0, 1000);

        foreach (var server in Servers)
        {
            server.HistoryUserIds = (server.HistoryUserIds ?? new List<string>()).Where(id => Guid.TryParse(id, out var guid) && guid != Guid.Empty)
                .DistinctBy(Guid.Parse).ToList();
            server.HistoryMatches = (server.HistoryMatches ?? new List<HistoryMatch>())
                .Where(m => m is not null && Guid.TryParse(m.SourceUserId, out var source) && source != Guid.Empty && Guid.TryParse(m.LocalUserId, out var local) && local != Guid.Empty)
                .DistinctBy(m => Guid.Parse(m.SourceUserId)).DistinctBy(m => Guid.Parse(m.LocalUserId)).ToList();
            server.LinkMaxStreams = Math.Clamp(server.LinkMaxStreams, 0, 1000);
            server.LinkTakeMaxStreams = Math.Clamp(server.LinkTakeMaxStreams, 0, 1000);
            server.LinkStreamSpeedMbps = Math.Clamp(server.LinkStreamSpeedMbps, 0, 100_000);
            server.LinkScheduledStreamSpeedMbps = Math.Clamp(server.LinkScheduledStreamSpeedMbps, 0, 100_000);
        }

        LastRunFailures ??= new List<SyncRunFailure>();

        foreach (var server in Servers)
        {
            if (string.IsNullOrWhiteSpace(server.Key))
            {
                server.Key = SourceServer.NewKey();
            }

            server.Name = server.Name?.Trim() ?? string.Empty;
            server.Url = (server.Url ?? string.Empty).Trim().TrimEnd('/');
            server.LibraryMappings ??= new List<LibraryMapping>();
            server.LibraryMappings.RemoveAll(entry => entry is null);
            foreach (var mapping in server.LibraryMappings)
            {
                mapping.LocalRootPath = NormalizePathOrNull(mapping.LocalRootPath) ?? string.Empty;
                mapping.SanitizeSourceFolders();
            }
        }

        TempDownloadPath = NormalizePathOrNull(TempDownloadPath);
        RecyclingBinPath = NormalizePathOrNull(RecyclingBinPath);
    }

    /// <summary>Returns the full form of a path, or null when it is relative or cannot be parsed.</summary>
    private static string? NormalizePathOrNull(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        try
        {
            // A relative path would resolve against a folder nobody chose.
            if (!Path.IsPathFullyQualified(path))
            {
                return null;
            }

            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or PathTooLongException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>
    /// Gets or sets the last run failure of each sync type, shown on the dashboard.
    /// It is a list because Jellyfin's XML serialization does not round trip a dictionary.
    /// </summary>
    public List<SyncRunFailure> LastRunFailures { get; set; } = new();

    /// <summary>Keeps the choices of a list this version knows, once each.</summary>
    private static List<T> Known<T>(List<T>? choices)
        where T : struct, Enum => (choices ?? new List<T>()).Where(Enum.IsDefined).Distinct().ToList();
}
