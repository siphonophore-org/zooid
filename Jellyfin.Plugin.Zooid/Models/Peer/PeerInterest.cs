using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Queue;
using Jellyfin.Plugin.Zooid.Utilities;

namespace Jellyfin.Plugin.Zooid.Models.Peer;

/// <summary>
/// What this server wants to hear about from one peer, so the peer sends only hints that matter here.
/// </summary>
public class PeerInterest
{
    /// <summary>Gets or sets the kinds of hint this server accepts.</summary>
    public List<HintKind> Kinds { get; set; } = new();

    /// <summary>Gets or sets the mapped libraries, by the peer's root folder.</summary>
    public List<PeerInterestLibrary> Libraries { get; set; } = new();

    /// <summary>Gets or sets a hash of the two lists, so a peer can tell when they changed.</summary>
    public string Revision { get; set; } = string.Empty;

    /// <summary>Builds what this server wants from one peer, from the settings and that peer's entry.</summary>
    /// <param name="config">The plugin settings, which decide the kinds of change this server accepts.</param>
    /// <param name="entry">The peer's server entry.</param>
    /// <returns>The interest, with its revision set.</returns>
    public static PeerInterest For(PluginConfiguration config, SourceServer entry)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(entry);
        var interest = new PeerInterest
        {
            Kinds = HintProtocol.AcceptedKinds(config).Where(entry.Takes).ToList(),
            Libraries = entry.GetEnabledLibraryMappings()
                .SelectMany(m => m.SourceRoots().Select(root => (m, Root: root)))
                .Select(pair => new PeerInterestLibrary
                {
                    Root = pair.Root,
                    FilterMode = pair.m.FilterMode,
                    Filtered = pair.m.FilterMode == LibraryFilterMode.AllowAll
                        ? new List<string>()
                        : (pair.m.FilteredItems ?? new List<FilteredItem>()).Select(f => f.Path).Where(p => !string.IsNullOrWhiteSpace(p)).OrderBy(p => p, StringComparer.Ordinal).ToList(),
                    Excluded = (pair.m.ExcludedSourceFolders ?? new List<string>())
                        .Where(folder => HintMapping.IsUnder(folder, pair.Root) && !HintMapping.IsUnder(pair.Root, folder))
                        .OrderBy(folder => folder, StringComparer.Ordinal)
                        .ToList()
                })
                .OrderBy(l => l.Root, StringComparer.Ordinal)
                .ToList()
        };
        interest.Revision = HashUtilities.Sha256Hex(JsonSerializer.Serialize(new { interest.Kinds, interest.Libraries }), 16).ToUpperInvariant();
        return interest;
    }

    /// <summary>Whether a change belongs to something this server wants to hear about.</summary>
    /// <param name="kind">The kind of change.</param>
    /// <param name="itemPath">The item's path on the peer, or null for a change with no item.</param>
    /// <returns><c>true</c> when the peer should send it.</returns>
    public bool Wants(HintKind kind, string? itemPath)
    {
        if (!Kinds.Contains(kind))
        {
            return false;
        }

        if (kind == HintKind.People)
        {
            return true;
        }

        if (string.IsNullOrEmpty(itemPath))
        {
            return false;
        }

        var library = Libraries
            .Where(l => HintMapping.IsUnder(itemPath, l.Root))
            .OrderByDescending(l => l.Root.Length)
            .FirstOrDefault();
        if (library is null || library.Excluded.Any(folder => HintMapping.IsUnder(itemPath, folder)))
        {
            return false;
        }

        return library.FilterMode == LibraryFilterMode.AllowAll
            || library.Filtered.Count == 0
            || !PathUtilities.IsItemFiltered(itemPath, library.Root, library.FilterMode, library.Filtered.Select(p => new FilteredItem { Path = p }).ToList());
    }
}
