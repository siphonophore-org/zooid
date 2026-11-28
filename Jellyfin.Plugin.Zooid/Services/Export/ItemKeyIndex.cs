using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.Export;

namespace Jellyfin.Plugin.Zooid.Services.Export;

/// <summary>
/// Finds a local item for an exported one: by provider IDs, then by its series and episode, then by its path in its library.
/// </summary>
public sealed class ItemKeyIndex
{
    private readonly Dictionary<string, Guid> _byProvider = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> _byEpisode = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Guid> _byPath = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Adds a local item.
    /// </summary>
    /// <param name="key">The local item's key.</param>
    /// <param name="id">The local item's ID.</param>
    public void Add(ExportedItemKey key, Guid id)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var provider in key.ProviderIds.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
        {
            _byProvider.TryAdd(ProviderKey(key.Kind, provider.Key, provider.Value), id);
        }

        if (key.Season is { } season && key.Episode is { } episode)
        {
            foreach (var series in key.SeriesProviderIds.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
            {
                _byEpisode.TryAdd(EpisodeKey(series.Key, series.Value, season, episode), id);
            }
        }

        if (key.Library.Length > 0 && key.RelativePath.Length > 0)
        {
            _byPath.TryAdd(key.Library + "|" + key.RelativePath, id);
        }
    }

    /// <summary>
    /// Finds the local item for an exported one.
    /// </summary>
    /// <param name="key">The exported item's key.</param>
    /// <returns>The local item's ID, or null when nothing matches.</returns>
    public Guid? Find(ExportedItemKey key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (var provider in key.ProviderIds.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
        {
            if (_byProvider.TryGetValue(ProviderKey(key.Kind, provider.Key, provider.Value), out var id))
            {
                return id;
            }
        }

        if (key.Season is { } season && key.Episode is { } episode)
        {
            foreach (var series in key.SeriesProviderIds.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
            {
                if (_byEpisode.TryGetValue(EpisodeKey(series.Key, series.Value, season, episode), out var id))
                {
                    return id;
                }
            }
        }

        return _byPath.TryGetValue(key.Library + "|" + key.RelativePath, out var byPath) ? byPath : null;
    }

    private static string ProviderKey(string kind, string provider, string value) => kind + "|" + provider + "|" + value;

    private static string EpisodeKey(string provider, string value, int season, int episode) =>
        string.Create(CultureInfo.InvariantCulture, $"{provider}|{value}|{season}|{episode}");
}
