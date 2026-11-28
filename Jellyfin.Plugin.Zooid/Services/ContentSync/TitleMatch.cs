using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.Zooid.Services.ContentSync;

/// <summary>
/// Decides whether two titles from different servers are the same title: by provider IDs first, then by folder name.
/// So <c>Star Wars (1977)</c> and <c>Star Wars (1977) [tmdbid-11]</c> are one title.
/// </summary>
public static partial class TitleMatch
{
    /// <summary>
    /// Checks whether two titles are the same.
    /// </summary>
    /// <param name="providersA">The first title's provider IDs, such as Tmdb to 11.</param>
    /// <param name="folderA">The first title's folder name.</param>
    /// <param name="providersB">The second title's provider IDs.</param>
    /// <param name="folderB">The second title's folder name.</param>
    /// <returns><c>true</c> when a shared provider has the same ID, or no provider is shared and the folder names match.</returns>
    public static bool Same(IReadOnlyDictionary<string, string>? providersA, string? folderA, IReadOnlyDictionary<string, string>? providersB, string? folderB)
    {
        var shared = (providersA ?? Empty).Keys.Intersect((providersB ?? Empty).Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (shared.Count > 0)
        {
            return shared.Any(k => string.Equals(Value(providersA!, k), Value(providersB!, k), StringComparison.OrdinalIgnoreCase));
        }

        var a = Folder(folderA);
        return a.Length > 0 && string.Equals(a, Folder(folderB), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Normalizes a folder name for matching: drops provider tags in brackets and extra spaces.
    /// </summary>
    /// <param name="folder">The folder name.</param>
    /// <returns>The name to compare.</returns>
    public static string Folder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
        {
            return string.Empty;
        }

        var stripped = ProviderTag().Replace(folder, string.Empty);
        return Spaces().Replace(stripped, " ").Trim();
    }

    private static readonly Dictionary<string, string> Empty = new();

    private static string Value(IReadOnlyDictionary<string, string> providers, string key) =>
        providers.First(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    [GeneratedRegex(@"\s*[\[\{](?:tmdb|tvdb|imdb|tmdbid|tvdbid|imdbid)[-=][^\]\}]*[\]\}]", RegexOptions.IgnoreCase)]
    private static partial Regex ProviderTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
