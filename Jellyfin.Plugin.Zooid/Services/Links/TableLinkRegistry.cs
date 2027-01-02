using System;
using System.Collections.Generic;
using System.Linq;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Zooid.Services.Links;

/// <summary>
/// This server's links and converted copies, read from the content sync table. Lookups run on every path miss, so the table
/// is read once into a snapshot and read again when one is written or removed, or after a short while.
/// </summary>
[PluginService(ServiceLifetime.Singleton, ServiceType = typeof(ILinkRegistry))]
public sealed class TableLinkRegistry : ILinkRegistry
{
    private static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(30);

    private readonly IServiceProvider _services;
    private readonly object _loadLock = new();
    private volatile LoadedLinks? _snapshot;

    /// <summary>
    /// Initializes a new instance of the <see cref="TableLinkRegistry"/> class.
    /// </summary>
    /// <param name="services">Resolves the content sync table on first use.</param>
    public TableLinkRegistry(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
    }

    /// <inheritdoc />
    public string? LinkPathFor(string copiedPath)
    {
        if (LinkPaths.LinkPathFor(copiedPath) is not { } candidate)
        {
            return null;
        }

        var held = Snapshot();
        if (held.ByLinkPath.TryGetValue(candidate, out var entry) && string.Equals(entry.CopiedPath, copiedPath, StringComparison.OrdinalIgnoreCase))
        {
            return entry.LinkPath;
        }

        return held.Converted[LinkPaths.StemOf(copiedPath)].FirstOrDefault(row => LinkPaths.StandsInFor(row, copiedPath) && !string.Equals(row.LocalPath, copiedPath, StringComparison.Ordinal))?.LocalPath;
    }

    /// <inheritdoc />
    public string? CopiedPathFor(string linkPath)
        => Find(linkPath)?.CopiedPath
            ?? (!CanBeConverted(linkPath) ? null : Snapshot().Converted[LinkPaths.StemOf(linkPath)]
                .FirstOrDefault(row => string.Equals(row.LocalPath, linkPath, StringComparison.OrdinalIgnoreCase)) is { } row ? LinkPaths.CopiedPathOf(row) : null);

    /// <summary>Says whether a file has a container a converted copy can have, so every other file is answered without the table.</summary>
    private static bool CanBeConverted(string path)
        => !string.IsNullOrEmpty(path)
            && ConversionProfiles.VideoExtensions.Concat(ConversionProfiles.MusicExtensions).Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public LinkEntry? Find(string linkPath)
        => !string.IsNullOrEmpty(linkPath)
            && linkPath.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase)
            && Snapshot().ByLinkPath.TryGetValue(linkPath, out var entry)
                ? entry
                : null;

    /// <inheritdoc />
    public void Invalidate() => _snapshot = null;

    /// <summary>
    /// Returns the links by path, reloading a stale snapshot under a lock so readers of a fresh one never wait on the database.
    /// </summary>
    private LoadedLinks Snapshot()
    {
        if (_snapshot is { } current && DateTime.UtcNow - current.LoadedAt < MaxAge)
        {
            return current;
        }

        lock (_loadLock)
        {
            if (_snapshot is { } loaded && DateTime.UtcNow - loaded.LoadedAt < MaxAge)
            {
                return loaded;
            }

            // A failed read is retried on the next lookup, never stored as no links.
            var table = _services.GetRequiredService<ContentSyncTableManager>();
            if (table.TryGetLinks() is not { } rows || table.TryGetConverted() is not { } converted)
            {
                return _snapshot ?? new LoadedLinks(new Dictionary<string, LinkEntry>(StringComparer.OrdinalIgnoreCase), ByStem(Array.Empty<SyncItem>()), DateTime.MinValue);
            }

            var byLinkPath = new Dictionary<string, LinkEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                if (LinkPaths.CopiedPathOf(row) is { } copied)
                {
                    byLinkPath[row.LocalPath!] = new LinkEntry(row.LocalPath!, copied, row.SourceItemId, row.ServerKey, row.SourceSize);
                }
            }

            var read = new LoadedLinks(byLinkPath, ByStem(converted), DateTime.UtcNow);
            _snapshot = read;
            return read;
        }
    }

    private static ILookup<string, SyncItem> ByStem(IEnumerable<SyncItem> converted)
        => converted.ToLookup(row => LinkPaths.StemOf(row.LocalPath!), StringComparer.OrdinalIgnoreCase);

    /// <summary>The links read from the table, and when they were read.</summary>
    private sealed record LoadedLinks(IReadOnlyDictionary<string, LinkEntry> ByLinkPath, ILookup<string, SyncItem> Converted, DateTime LoadedAt);
}
