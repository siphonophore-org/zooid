using System;
using System.Collections.Generic;
using System.Linq;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Groups a film offered by several connections into one title by its provider IDs, whatever its folder is called.
/// </summary>
public static class TitleMatch
{
    private static readonly string[] FilmProviders = { "Tmdb", "Imdb", "Tvdb" };

    /// <summary>
    /// Gets the key a film is grouped by across connections: its first provider ID in a fixed order.
    /// </summary>
    /// <param name="providers">The film's provider IDs.</param>
    /// <returns>The key, such as <c>tmdb:11</c>, or null when it has none.</returns>
    public static string? FilmKey(IReadOnlyDictionary<string, string>? providers)
    {
        if (providers is null)
        {
            return null;
        }

        foreach (var name in FilmProviders)
        {
            var match = providers.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(p.Value));
            if (match.Key is not null)
            {
                return name.ToLowerInvariant() + ":" + match.Value.Trim().ToLowerInvariant();
            }
        }

        return null;
    }
}
