using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;

namespace Jellyfin.Plugin.Zooid.Models.Manage;

/// <summary>A managed server's link cache and pool cache settings, as its manager reads and saves them.</summary>
public sealed class ManagedCacheSettings
{
    /// <summary>Gets or sets how Cache size is chosen.</summary>
    public LinkCacheSizing LinkCacheSizing { get; set; }

    /// <summary>Gets or sets the fixed Cache size, in gigabytes.</summary>
    public int LinkCacheSizeGb { get; set; }

    /// <summary>Gets or sets the share of the available space the cache may use, in percent.</summary>
    public int LinkCachePercent { get; set; }

    /// <summary>Gets or sets the Cache location. Empty uses Jellyfin's cache folder.</summary>
    public string LinkCachePath { get; set; } = string.Empty;

    /// <summary>Gets or sets how many days a cached file is kept after it was last played.</summary>
    public int LinkCacheRetentionDays { get; set; }

    /// <summary>Gets or sets how many episodes are cached ahead of the one being watched.</summary>
    public int LinkCachePreCacheEpisodes { get; set; }

    /// <summary>Gets or sets which file the cache drops first when it is full.</summary>
    public CacheRemovalOrder LinkCacheRemovalOrder { get; set; }

    /// <summary>Gets or sets the most of Cache size the pool cache may use, in percent.</summary>
    public int PoolSharePercent { get; set; }

    /// <summary>Gets or sets how many holders should keep each title.</summary>
    public int HoldersPerTitle { get; set; }

    /// <summary>Gets or sets the most files one Fill pool cache run adds.</summary>
    public int PoolFilesPerRun { get; set; }

    /// <summary>Gets or sets the most one Fill pool cache run adds, in gigabytes.</summary>
    public int PoolGbPerRun { get; set; }

    /// <summary>Gets or sets the most pool fills may use, in Mbps.</summary>
    public int PoolFillSpeedMbps { get; set; }

    /// <summary>Gets or sets the most pool fills and pool serving may move each month, in gigabytes.</summary>
    public int MonthlyDataGb { get; set; }
}
