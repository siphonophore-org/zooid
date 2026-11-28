using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Depots;
using Jellyfin.Plugin.Zooid.Services.ContentSync;

namespace Jellyfin.Plugin.Zooid.Services.Depots;

/// <summary>
/// Turns this server's link rows into whole titles for the planner: every episode of a series and every version of a film,
/// keyed by the source's server ID and the title folder on that source, so every holder names a title the same way.
/// </summary>
public static class PoolTitles
{
    /// <summary>How far back New and Watching look.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromDays(30);

    /// <summary>
    /// Builds the key a title has on every server.
    /// </summary>
    /// <param name="sourceServerId">The source's server ID.</param>
    /// <param name="titlePath">The title folder's path on the source, or the file's path when it sits right in the library.</param>
    /// <returns>The title key.</returns>
    public static string TitleKey(string sourceServerId, string titlePath) => sourceServerId + "|" + titlePath;

    /// <summary>
    /// Reads the source's server ID back out of a title key.
    /// </summary>
    /// <param name="titleKey">The title key.</param>
    /// <returns>The source's server ID, or the whole key when it has no separator.</returns>
    public static string SourceOf(string titleKey)
    {
        ArgumentNullException.ThrowIfNull(titleKey);
        var cut = titleKey.IndexOf('|', StringComparison.Ordinal);
        return cut >= 0 ? titleKey[..cut] : titleKey;
    }

    /// <summary>
    /// Groups link rows into titles and scores how new and how watched each is.
    /// </summary>
    /// <param name="links">This server's link rows.</param>
    /// <param name="config">Finds each row's source and library mapping.</param>
    /// <param name="playsOf">How often a row's file was played on its source in the last 30 days.</param>
    /// <param name="nowUtc">The current time.</param>
    /// <returns>The titles, in title key order. A row with no source, mapping, size, or item ID is left out.</returns>
    public static IReadOnlyList<PoolCandidate> Build(IEnumerable<SyncItem> links, PluginConfiguration config, Func<SyncItem, int> playsOf, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(links);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(playsOf);

        var groups = new Dictionary<string, (string ServerKey, string ServerId, string TitlePath, List<SyncItem> Rows)>(StringComparer.Ordinal);
        foreach (var row in links)
        {
            if (row.SourceSize <= 0 || string.IsNullOrEmpty(row.SourceItemId) || string.IsNullOrEmpty(row.SourcePath)
                || config.FindServer(row.ServerKey) is not { IsEnabled: true, IsConfigured: true } server || server.PeerId.Length == 0)
            {
                continue;
            }

            var mapping = server.LibraryMappings.FirstOrDefault(m => string.Equals(m.SourceLibraryId, row.SourceLibraryId, StringComparison.OrdinalIgnoreCase));
            if (mapping is null || mapping.SourceRoots().Count == 0)
            {
                continue;
            }

            var titlePath = TitlePath(mapping.SourceRootFor(row.SourcePath), row.SourcePath);
            var key = TitleKey(server.PeerId, titlePath);
            if (!groups.TryGetValue(key, out var group))
            {
                groups[key] = group = (server.Key, server.PeerId, titlePath, new List<SyncItem>());
            }

            group.Rows.Add(row);
        }

        var watched = groups.ToDictionary(g => g.Key, g => g.Value.Rows.Sum(r => Math.Max(0, playsOf(r))), StringComparer.Ordinal);
        var most = watched.Values.DefaultIfEmpty(0).Max();
        return groups
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new PoolCandidate(
                new PlanTitle(
                    g.Key,
                    g.Value.Rows.Sum(r => r.SourceSize),
                    g.Value.Rows.Any(r => IsNested(g.Value.TitlePath, r.SourcePath)),
                    g.Value.Rows.Max(r => Newness(r.SourceCreateDate, nowUtc)),
                    most == 0 ? 0 : watched[g.Key] / (double)most,
                    0),
                g.Value.ServerKey,
                g.Value.ServerId,
                g.Value.Rows))
            .ToList();
    }

    /// <summary>
    /// Says why a title scores as it does: the part of its score that weighs most.
    /// </summary>
    /// <param name="title">The title.</param>
    /// <param name="nowUtc">The current time, whose month picks the random part.</param>
    /// <returns>The reason.</returns>
    public static PoolReason ReasonOf(PlanTitle title, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(title);
        var newPart = DepotPlanner.NewWeight * Math.Clamp(title.New, 0, 1);
        var watchingPart = DepotPlanner.WatchingWeight * Math.Clamp(title.Watching, 0, 1);
        var randomPart = DepotPlanner.Score(title, nowUtc.ToString("yyyy-MM", CultureInfo.InvariantCulture)) - newPart - watchingPart;
        if (watchingPart >= newPart && watchingPart >= randomPart)
        {
            return PoolReason.Watching;
        }

        return newPart >= randomPart ? PoolReason.New : PoolReason.Random;
    }

    /// <summary>How new a file is, 1 when just added and 0 once it is older than <see cref="Window"/>.</summary>
    private static double Newness(DateTime createdUtc, DateTime nowUtc)
        => Math.Clamp(1 - ((nowUtc - createdUtc).TotalDays / Window.TotalDays), 0, 1);

    /// <summary>The title folder a source file belongs to, on the source, or the file itself when it sits right in the library.</summary>
    private static string TitlePath(string sourceRoot, string sourcePath)
    {
        var folder = PathPlacement.TitleFolder(sourceRoot, sourcePath);
        if (folder is null)
        {
            return sourcePath;
        }

        var root = sourceRoot.TrimEnd('/', '\\');
        return sourcePath[..(root.Length + 1 + folder.Length)];
    }

    /// <summary>Whether a file sits in a folder below its title folder, as an episode in a season folder does.</summary>
    private static bool IsNested(string titlePath, string sourcePath)
        => sourcePath.Length > titlePath.Length + 1 && sourcePath.AsSpan(titlePath.Length + 1).IndexOfAny('/', '\\') >= 0;
}
