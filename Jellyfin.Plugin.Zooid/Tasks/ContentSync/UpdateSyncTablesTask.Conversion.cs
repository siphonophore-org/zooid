using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Peer;
using Jellyfin.Plugin.Zooid.Models.Sources;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Conversion;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Services.Sources;
using Jellyfin.Plugin.Zooid.Utilities;
using Microsoft.Extensions.Logging;
using Siphonophore.Stolon;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>
/// The scan's rules for converted copies. A title is held here once, as its original or as a converted copy, and an original always wins over a copy another server passes on.
/// </summary>
public partial class UpdateSyncTablesTask
{
    private static readonly TimeSpan SameRunTime = TimeSpan.FromSeconds(2);

    /// <summary>The source items offered this run, and where their files would sit here.</summary>
    private readonly HashSet<string> _offeredIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _offeredPaths = new(StringComparer.Ordinal);

    /// <summary>The offers that take over the row of a converted copy, as new id to old, and the old ids whose rows moved this run.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _takeovers = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _takenOver = new(StringComparer.OrdinalIgnoreCase);

    private ContentSyncTableManager? Table => Manager as ContentSyncTableManager;

    private static string IdOf(ContentRefreshWork offer) => offer.SourceItem.Id?.ToString("N", CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>Names a title by its path without the container, apart for songs, whose covers and videos can share a name.</summary>
    private static string TitleKey(string localPath) => (LinkPaths.IsSong(localPath) ? "song|" : "video|") + LinkPaths.StemOf(localPath);

    /// <summary>Forgets what the last run offered and moved.</summary>
    private void ResetConversions()
    {
        _offeredIds.Clear();
        _offeredPaths.Clear();
        _takeovers.Clear();
        _takenOver.Clear();
    }

    /// <summary>
    /// Leaves out the converted copies another server holds when this server has or is offered the title otherwise, so no title arrives twice in two formats.
    /// </summary>
    /// <param name="offers">The offers that count so far, in rank order.</param>
    /// <param name="converted">What the offering server says about each converted copy among them.</param>
    /// <returns>The offers that count.</returns>
    private List<ContentRefreshWork> DropCoveredConversions(List<ContentRefreshWork> offers, Dictionary<ContentRefreshWork, PeerCopy> converted)
    {
        var kept = offers;
        if (converted.Count > 0)
        {
            var originals = new HashSet<string>(StringComparer.Ordinal);
            var copies = new Dictionary<string, List<ContentRefreshWork>>(StringComparer.Ordinal);
            foreach (var offer in offers)
            {
                if (string.IsNullOrEmpty(offer.SourceItem.Path) || LocalPathOf(offer, offer.SourceItem.Path) is not { } here)
                {
                    continue;
                }

                var title = TitleKey(here);
                if (!converted.ContainsKey(offer))
                {
                    originals.Add(title);
                    continue;
                }

                if (!copies.TryGetValue(title, out var same))
                {
                    copies[title] = same = new List<ContentRefreshWork>();
                }

                same.Add(offer);
            }

            var chosen = copies.ToDictionary(c => c.Key, c => BestCopy(c.Value, converted), StringComparer.Ordinal);

            kept = new List<ContentRefreshWork>(offers.Count);
            foreach (var offer in offers)
            {
                if (converted.TryGetValue(offer, out var copy) && LocalPathOf(offer, offer.SourceItem.Path!) is { } here
                    && (originals.Contains(TitleKey(here)) || !ReferenceEquals(chosen[TitleKey(here)], offer) || HoldsConvertedTitle(offer, copy)))
                {
                    _notTheirs.Add(IdOf(offer));
                    Logger.LogDebug("Left out {Path} offered by '{Server}': it is a converted copy of a title this server has or is offered otherwise", FormatUtilities.SanitizeForLog(offer.SourceItem.Path), offer.Source.Name);
                    continue;
                }

                kept.Add(offer);
            }
        }

        var adopts = ConversionProfiles.WishOf(ConfigManager.Configuration) is not null;
        foreach (var offer in kept)
        {
            _offeredIds.Add(IdOf(offer));
            if (adopts && !string.IsNullOrEmpty(offer.SourceItem.Path) && LocalPathOf(offer, offer.SourceItem.Path) is { } here)
            {
                _offeredPaths.Add(here);
            }
        }

        return kept;
    }

    /// <summary>
    /// Picks one of several converted copies of a title that no server offers as the original. The one already here stays, so scans never move between equals.
    /// </summary>
    private ContentRefreshWork BestCopy(List<ContentRefreshWork> offers, Dictionary<ContentRefreshWork, PeerCopy> converted)
    {
        if (offers.Count == 1 || offers.Find(AlreadyTook) is not null)
        {
            return offers.Find(AlreadyTook) ?? offers[0];
        }

        var config = ConfigManager.Configuration;
        var wish = ConversionProfiles.WishOf(config);
        var format = ConversionProfiles.FormatText(wish, LinkPaths.IsSong(offers[0].SourceItem.Path));
        var options = offers.ToDictionary(
            offer => new SourceOption(
                offer.Source.Server.PeerId,
                offer.Source.Client.PeerRating,
                config.Servers.IndexOf(offer.Source.Server),
                false,
                Load: offer.Source.Client.PeerLoad?.Total ?? 0,
                File: format is not null && converted[offer].Conversion?.Format == format ? SourceFile.MatchingCopy : SourceFile.OtherCopy,
                Size: converted[offer].Size,
                Misses: wish is null ? 0 : ConversionPlanner.Misses(ConversionSource.Of(offer.SourceItem), wish)),
            offer => offer,
            ReferenceEqualityComparer.Instance as IEqualityComparer<SourceOption>);
        return options[SourceDecisionEngine.Order(options.Keys, new SourceNeed(false, true, config.ConversionFallback))[0]];
    }

    /// <summary>
    /// Says whether a new offer of a converted copy brings a title this server has already, or one that belongs to a server it syncs with and that is away.
    /// </summary>
    /// <param name="offer">The offer.</param>
    /// <param name="copy">What the offering server says about the copy.</param>
    /// <returns><c>true</c> to leave the offer out. An offer this server already took always counts.</returns>
    internal bool HoldsConvertedTitle(ContentRefreshWork offer, PeerCopy copy)
    {
        if (Table is not { } table || AlreadyTook(offer) || LocalPathOf(offer, offer.SourceItem.Path!) is not { } here)
        {
            return false;
        }

        if (DecidedElsewhere(ConfigManager.Configuration, _localServerId, offer.Source.Key, copy.OriginServerId, here) is not null)
        {
            return true;
        }

        var stem = LinkPaths.StemOf(here);
        var holder = table.GetHoldingPath(here)
            ?? (string.IsNullOrEmpty(copy.OriginalPath) ? null : table.GetHoldingPath(stem + Path.GetExtension(copy.OriginalPath)));
        if (holder is not null && !(holder.IsConverted && MayTakeOver(holder, offer, toOriginal: false)))
        {
            return true;
        }

        try
        {
            return Path.GetDirectoryName(here) is { Length: > 0 } folder && Directory.Exists(folder)
                && Directory.EnumerateFiles(folder).Any(file => TitleKey(file) == TitleKey(here)
                    && MediaExtensions.Contains(Path.GetExtension(file))
                    && !string.Equals(file, holder?.LocalPath, StringComparison.Ordinal));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogDebug(ex, "Could not look for other files of {Path}", FormatUtilities.SanitizeForLog(here));
            return true;
        }
    }

    /// <summary>
    /// Says whether this server has a row for an offer from the server that makes it. Servers with the same paths give an original and its converted copy the same id, so the id alone never tells.
    /// </summary>
    private bool AlreadyTook(ContentRefreshWork offer)
        => Table?.GetByKey(IdOf(offer)) is { } row && (string.IsNullOrEmpty(row.ServerKey) || string.Equals(row.ServerKey, offer.Source.Key, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Says whether an offer may take over the row of a converted copy of the same title.
    /// An original always replaces a copy that was passed on. Any other row moves only when its server has given the title up, so an outage never moves it.
    /// </summary>
    private bool MayTakeOver(SyncItem held, ContentRefreshWork offer, bool toOriginal)
    {
        var sameId = string.Equals(held.SourceItemId, IdOf(offer), StringComparison.OrdinalIgnoreCase);
        if (held.Status == SyncStatus.Ignored || (!sameId && _offeredIds.Contains(held.SourceItemId)))
        {
            return false;
        }

        return (toOriginal && !held.ConvertedForHere)
            || string.Equals(held.ServerKey, offer.Source.Key, StringComparison.OrdinalIgnoreCase)
            || !ConfigManager.Configuration.GetPullServers().Any(s => string.Equals(s.Key, held.ServerKey, StringComparison.OrdinalIgnoreCase))
            || (!IsIncrementalRun && ListedCleanly(held.ServerKey ?? string.Empty));
    }

    /// <summary>
    /// Finds the row of a converted copy a new offer takes over, so the file here is kept or replaced and no second one arrives.
    /// </summary>
    /// <param name="source">The offer, which has no row of its own.</param>
    /// <param name="sourceItemId">The offered item's id.</param>
    /// <param name="localPath">Where the offered file would sit here.</param>
    /// <param name="leave">Whether the offer is passed over, since a copy it may not take holds its place.</param>
    /// <returns>The row under its new id, or null when no converted copy holds the title.</returns>
    private SyncItem? TakeOver(ContentRefreshWork source, string sourceItemId, string localPath, out bool leave)
    {
        leave = false;
        if (Table?.GetHoldingPath(localPath) is not { IsConverted: true } held)
        {
            return null;
        }

        if (!MayTakeOver(held, source, toOriginal: true))
        {
            leave = true;
            Logger.LogDebug("Passed over {Path}: a converted copy from another file holds its place at {LocalPath}", FormatUtilities.SanitizeForLog(source.SourceItem.Path), FormatUtilities.SanitizeForLog(held.LocalPath));
            return null;
        }

        // A copy made from another file never counts as this one's.
        if (!held.ConvertedForHere || !string.Equals(LinkPaths.CopiedPathOf(held), localPath, StringComparison.Ordinal))
        {
            held.ConvertedFrom = 0;
            held.Conversion = null;
        }

        _takeovers[sourceItemId] = held.SourceItemId;
        held.SourceItemId = sourceItemId;
        held.SourceLibraryId = source.Mapping.SourceLibraryId;
        held.LocalLibraryId = source.Mapping.LocalLibraryId;
        return held;
    }

    /// <summary>
    /// Moves the stored row of a converted copy to the offer that takes it over, once that offer is about to be stored.
    /// The row keeps its place in the table, so a stop in between leaves one row and never two.
    /// </summary>
    private void SettleTakeover(SyncItem record)
    {
        if (!_takeovers.TryRemove(record.SourceItemId, out var old))
        {
            return;
        }

        _takenOver[old] = 0;
        if (Table?.Rekey(old, record.SourceItemId) == true)
        {
            Logger.LogDebug("The converted copy {Path} now follows the file '{Source}'", FormatUtilities.SanitizeForLog(record.LocalPath), FormatUtilities.SanitizeForLog(record.SourcePath));
        }
    }

    /// <summary>
    /// Takes an untracked file as the converted copy of a new offer when it has the title's name, a converted container, and the same running time, as after a table reset.
    /// Without this the original would arrive beside it.
    /// </summary>
    /// <param name="fresh">The offer's new row.</param>
    /// <param name="source">The offer.</param>
    /// <param name="localPath">Where the original would sit here.</param>
    /// <param name="cancellationToken">Cancels the read of the file's origin.</param>
    /// <returns>The row, settled when a file was found.</returns>
    private async Task<SyncItem?> AdoptConvertedAsync(SyncItem fresh, ContentRefreshWork source, string localPath, CancellationToken cancellationToken)
    {
        if (!IsIncrementalRun && FindConverted(source, localPath) is { } found)
        {
            var copy = await source.Source.Client.CopyAtAsync(source.SourceItem.Path, cancellationToken).ConfigureAwait(false);
            fresh.LocalPath = found.FullName;
            fresh.ConvertedSize = found.Length;
            fresh.ConvertedFrom = copy?.Converted == true ? 0 : fresh.SourceSize;

            // How a file found here was made is not known, unless the server it follows holds the very same copy.
            fresh.Conversion = copy is { Converted: true, Conversion.IsValid: true } && copy.Size == found.Length ? copy.Conversion : null;
            fresh.OriginServerId = !string.IsNullOrEmpty(copy?.OriginServerId) ? copy.OriginServerId : source.Source.Server.PeerId;
            fresh.Status = SyncStatus.Synced;
            fresh.PendingType = null;
            fresh.Kept = KeptReason.Own;
            Logger.LogDebug("Took {Path} as the converted copy of {Source}", FormatUtilities.SanitizeForLog(found.FullName), FormatUtilities.SanitizeForLog(fresh.SourcePath));
        }

        return Stamp(fresh, source);
    }

    private FileInfo? FindConverted(ContentRefreshWork source, string localPath)
    {
        if (ConversionProfiles.WishOf(ConfigManager.Configuration) is null || File.Exists(localPath) || source.SourceItem.RunTimeTicks is not > 0)
        {
            return null;
        }

        var extensions = LinkPaths.IsSong(localPath) ? ConversionProfiles.MusicExtensions : ConversionProfiles.VideoExtensions;
        foreach (var extension in extensions)
        {
            var path = LinkPaths.StemOf(localPath) + extension;
            if (File.Exists(path) && !_offeredPaths.Contains(path) && Table?.GetByLocalPath(path) is null
                && _libraryManager.FindByPath(path, false) is { RunTimeTicks: > 0 } item
                && Math.Abs(item.RunTimeTicks.Value - source.SourceItem.RunTimeTicks.Value) <= Math.Max(SameRunTime.Ticks, source.SourceItem.RunTimeTicks.Value / 100))
            {
                return new FileInfo(path);
            }
        }

        return null;
    }
}
