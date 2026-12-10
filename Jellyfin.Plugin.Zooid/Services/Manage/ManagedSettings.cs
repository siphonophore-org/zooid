using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Manage;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Services.Manage;

/// <summary>
/// Reads and writes the part of this server's settings its manager may change: the cache settings, and its connections.
/// Every write goes to a copy, which is then saved as a page save would, so the same checks and clean up run.
/// </summary>
public static class ManagedSettings
{
    /// <summary>Reads the cache settings.</summary>
    /// <param name="config">The settings.</param>
    /// <returns>The cache settings.</returns>
    public static ManagedCacheSettings CacheOf(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new ManagedCacheSettings
        {
            LinkCacheSizing = config.LinkCacheSizing,
            LinkCacheSizeGb = config.LinkCacheSizeGb,
            LinkCachePercent = config.LinkCachePercent,
            LinkCachePath = config.LinkCachePath ?? string.Empty,
            LinkCacheRetentionDays = config.LinkCacheRetentionDays,
            LinkCachePreCacheEpisodes = config.LinkCachePreCacheEpisodes,
            LinkCacheRemovalOrder = config.LinkCacheRemovalOrder,
            PoolSharePercent = config.PoolSharePercent,
            HoldersPerTitle = config.HoldersPerTitle,
            PoolFilesPerRun = config.PoolFilesPerRun,
            PoolGbPerRun = config.PoolGbPerRun,
            PoolFillSpeedMbps = config.PoolFillSpeedMbps,
            MonthlyDataGb = config.MonthlyDataGb
        };
    }

    /// <summary>Gives a copy of the settings with the manager's cache settings written in.</summary>
    /// <param name="config">The settings now.</param>
    /// <param name="cache">The manager's cache settings.</param>
    /// <returns>The copy to save.</returns>
    public static PluginConfiguration WithCache(PluginConfiguration config, ManagedCacheSettings cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        var copy = Copy(config);
        copy.LinkCacheSizing = cache.LinkCacheSizing;
        copy.LinkCacheSizeGb = cache.LinkCacheSizeGb;
        copy.LinkCachePercent = cache.LinkCachePercent;
        copy.LinkCachePath = (cache.LinkCachePath ?? string.Empty).Trim();
        copy.LinkCacheRetentionDays = cache.LinkCacheRetentionDays;
        copy.LinkCachePreCacheEpisodes = cache.LinkCachePreCacheEpisodes;
        copy.LinkCacheRemovalOrder = cache.LinkCacheRemovalOrder;
        copy.PoolSharePercent = cache.PoolSharePercent;
        copy.HoldersPerTitle = cache.HoldersPerTitle;
        copy.PoolFilesPerRun = cache.PoolFilesPerRun;
        copy.PoolGbPerRun = cache.PoolGbPerRun;
        copy.PoolFillSpeedMbps = cache.PoolFillSpeedMbps;
        copy.MonthlyDataGb = cache.MonthlyDataGb;
        return copy;
    }

    /// <summary>
    /// Gives a copy of the settings with the manager's edit of one connection written in, moved to its rank.
    /// The manager's own connection stays on and keeps its address lock, so an edit can never shut the manager out.
    /// </summary>
    /// <param name="config">The settings now.</param>
    /// <param name="serverId">The server ID of the connection to edit.</param>
    /// <param name="edit">The manager's edit.</param>
    /// <param name="managerId">The manager's server ID.</param>
    /// <param name="libraries">This server's libraries by plain ID, with their folders. Offered libraries and mappings must name one, and a mapping's local folders must sit inside its library's folders.</param>
    /// <param name="userIds">The IDs of this server's users, which Plays as must name.</param>
    /// <returns>The copy to save, or null when no such connection is here.</returns>
    public static PluginConfiguration? WithConnection(PluginConfiguration config, string serverId, ManagedConnectionEdit edit, string managerId, IReadOnlyDictionary<string, IReadOnlyList<string>> libraries, ISet<string> userIds)
    {
        ArgumentNullException.ThrowIfNull(edit);
        ArgumentNullException.ThrowIfNull(libraries);
        ArgumentNullException.ThrowIfNull(userIds);
        var copy = Copy(config);
        var server = copy.Servers.FirstOrDefault(s => s.Identity?.Accepted == true && string.Equals(s.PeerId, serverId, StringComparison.Ordinal));
        if (server is null)
        {
            return null;
        }

        var isManager = string.Equals(serverId, managerId, StringComparison.Ordinal);
        server.Name = (edit.Name ?? string.Empty).Trim();
        server.IsEnabled = isManager || edit.IsEnabled;
        server.Mode = edit.Mode;
        server.SyncContent = edit.SyncContent;
        server.SyncMetadata = edit.SyncMetadata;
        server.SyncPeople = edit.SyncPeople;
        server.ReaderRating = edit.ReaderRating;
        server.PlaysAsUserId = userIds.Contains(Normal(edit.PlaysAsUserId)) ? edit.PlaysAsUserId : string.Empty;
        server.OfferDefaultLibraries = edit.OfferDefaultLibraries;
        server.OfferedLibraryIds = edit.OfferDefaultLibraries
            ? copy.DefaultOfferedLibraryIds.ToList()
            : (edit.OfferedLibraryIds ?? new List<string>()).Where(id => libraries.ContainsKey(Normal(id))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        server.AllowLinking = edit.AllowLinking;
        server.LinkCompatibility = edit.LinkCompatibility;
        server.LinkMaxStreams = edit.LinkMaxStreams;
        server.LinkHonorBitrateLimit = edit.LinkHonorBitrateLimit;
        server.LinkStreamSpeedMbps = edit.LinkStreamSpeedMbps;
        server.LinkScheduledStreamSpeedMbps = edit.LinkScheduledStreamSpeedMbps;
        server.Url = (edit.Url ?? string.Empty).Trim();
        server.AllowPrivateNetwork = edit.AllowPrivateNetwork;
        server.AlternativeUrls = (edit.AlternativeUrls ?? new List<AlternativeUrl>()).Where(a => !string.IsNullOrWhiteSpace(a?.Url)).ToList();
        if (!isManager)
        {
            server.AddressLock = (edit.AddressLock ?? new List<string>()).Select(a => (a ?? string.Empty).Trim()).Where(a => a.Length > 0).ToList();
        }

        // A mapping writes only inside its own library's folders here, so a manager can never point files elsewhere on this server.
        if (edit.LibraryMappings is { } mappings)
        {
            server.LibraryMappings = mappings.Where(m => m is not null
                && libraries.TryGetValue(Normal(m.LocalLibraryId), out var folders)
                && folders.Count > 0
                && m.LocalRoots().All(root => PathContainment.IsUnderAny(root, folders))).ToList();
        }

        // The entry moves to its rank among the connections, as the connection editor places it.
        var others = copy.Servers.Where(s => s.Identity?.Accepted == true && !ReferenceEquals(s, server)).ToList();
        var before = others.ElementAtOrDefault(Math.Max(1, edit.Rank) - 1);
        copy.Servers.Remove(server);
        copy.Servers.Insert(before is null ? copy.Servers.Count : copy.Servers.IndexOf(before), server);
        return copy;
    }

    /// <summary>Gives a deep copy of the settings, as the settings page would send them.</summary>
    /// <param name="config">The settings.</param>
    /// <returns>The copy.</returns>
    public static PluginConfiguration Copy(PluginConfiguration config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return JsonSerializer.Deserialize<PluginConfiguration>(JsonSerializer.Serialize(config))!;
    }

    /// <summary>Writes an ID the way the settings compare them, without dashes and in lower case.</summary>
    /// <param name="id">The ID.</param>
    /// <returns>The ID in its plain form.</returns>
    public static string Normal(string? id) => (id ?? string.Empty).Replace("-", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
}
