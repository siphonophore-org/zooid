using System;
using System.Collections.Concurrent;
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
using Jellyfin.Plugin.Zooid.Models.ContentSync.Configuration;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Cleanup;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Downloads;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Services.Links;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Utilities;
using Jellyfin.Sdk.Generated.Models;
using Siphonophore.Stolon;
using MediaBrowser.Controller.Library;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Tasks.ContentSync;

/// <summary>
/// Scans Content: walks every enabled library mapping, fetches its items, and turns each into a <see cref="SyncItem"/> whose status follows the approval settings.
/// Items the sources no longer hold are settled by Removed files.
/// </summary>
public partial class UpdateSyncTablesTask
    : RefreshSyncTaskBase<SyncItem, ContentRefreshWork, string>
{
    /// <summary>How many resolved rows are saved in one write.</summary>
    private const int ResolveBatch = 500;

    private readonly ILibraryManager _libraryManager;

    /// <summary>
    /// How many items each source reported for each mapping this run.
    /// A 0 stops the prune of that mapping's rows, since an empty answer cannot be told from a real removal, and -1 marks a whitelist that is empty on purpose.
    /// </summary>
    private readonly Dictionary<string, int> _seenPerMapping = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The source item ids left out this run because a blacklisted collection or playlist holds them, by the blacklisting mapping.
    /// It is kept for each mapping because a container can hold items from any library, and it is read at prune time so those rows go through approval.
    /// </summary>
    private readonly Dictionary<string, HashSet<string>> _blacklistExcludedByMapping = new(StringComparer.OrdinalIgnoreCase);

    private bool IsBlacklistExcluded(string? serverKey, string sourceLibraryId, string sourceItemIdN)
        => _blacklistExcludedByMapping.TryGetValue(MapKey(serverKey, sourceLibraryId), out var excluded)
            && excluded.Contains(sourceItemIdN);

    /// <summary>
    /// Two servers set up the same way give their libraries the same id, so a library id alone does
    /// not say whose library it is. Everything kept per mapping is keyed by the server entry as well.
    /// </summary>
    private static string MapKey(string? serverKey, string? sourceLibraryId) => (serverKey ?? string.Empty) + "|" + (sourceLibraryId ?? string.Empty);

    /// <summary>
    /// What a row's own server reported for its library this run. A row with no server on it, or one
    /// counted without a server, reads the count kept under the library id alone.
    /// </summary>
    private int SeenFor(SyncItem row)
        => _seenPerMapping.TryGetValue(MapKey(row.ServerKey, row.SourceLibraryId), out var own) ? own
            : _seenPerMapping.GetValueOrDefault(MapKey(null, row.SourceLibraryId), 0);

    private static LibraryMapping? MappingOf(SyncItem row, Dictionary<string, LibraryMapping> mappings)
        => mappings.TryGetValue(MapKey(row.ServerKey, row.SourceLibraryId), out var own) ? own
            : mappings.GetValueOrDefault(MapKey(null, row.SourceLibraryId));

    /// <summary>
    /// Every given server's mappings under the server's key, and the first of each library id under
    /// the id alone for a row that carries no server.
    /// </summary>
    private static Dictionary<string, LibraryMapping> MappingsByKey(IEnumerable<SourceServer> servers, bool enabledOnly)
    {
        var mappings = new Dictionary<string, LibraryMapping>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in servers)
        {
            foreach (var mapping in enabledOnly ? server.GetEnabledLibraryMappings() : server.LibraryMappings ?? new List<LibraryMapping>())
            {
                mappings.TryAdd(MapKey(server.Key, mapping.SourceLibraryId), mapping);
                mappings.TryAdd(MapKey(null, mapping.SourceLibraryId), mapping);
            }
        }

        return mappings;
    }

    /// <summary>
    /// Records how many items a mapping's fetch produced, merging with any earlier count for the same library id.
    /// A 0 sticks, a -1 never replaces a real answer, and positive counts add up.
    /// </summary>
    /// <param name="sourceLibraryId">The library's id on the source.</param>
    /// <param name="count">How many items the fetch produced, or -1 for a whitelist that is empty on purpose.</param>
    protected void RecordMappingSeen(string sourceLibraryId, int count) => RecordMappingSeen(null, sourceLibraryId, count);

    /// <summary>
    /// Records the count for one server's mapping. Another server's library with the same id is
    /// counted on its own, so a server that holds nothing never blocks the prune of this server's rows.
    /// </summary>
    /// <param name="serverKey">The server entry key, or null for the first source.</param>
    /// <param name="sourceLibraryId">The library's id on the source.</param>
    /// <param name="count">How many items the fetch produced, or -1 for a whitelist that is empty on purpose.</param>
    protected void RecordMappingSeen(string? serverKey, string sourceLibraryId, int count)
    {
        sourceLibraryId = MapKey(serverKey, sourceLibraryId);
        var hasExisting = _seenPerMapping.TryGetValue(sourceLibraryId, out var existing);
        if (hasExisting && existing == 0)
        {
            return;
        }

        if (count == 0)
        {
            _seenPerMapping[sourceLibraryId] = 0;
            return;
        }

        if (count == -1)
        {
            if (!hasExisting)
            {
                _seenPerMapping[sourceLibraryId] = -1;
            }

            return;
        }

        _seenPerMapping[sourceLibraryId] = !hasExisting || existing == -1 ? count : existing + count;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="UpdateSyncTablesTask"/> class.
    /// </summary>
    /// <param name="logger">Writes log entries.</param>
    /// <param name="configManager">Reads and saves the plugin settings.</param>
    /// <param name="manager">Reads and writes the sync table.</param>
    /// <param name="clientFactory">Builds the client for each source.</param>
    /// <param name="libraryManager">Reads and changes Jellyfin's library.</param>
    /// <param name="watermarks">Holds when each source was last scanned, or null when scans are never incremental.</param>
    /// <param name="linkFiles">Reads and writes link files, or null when linking is not available.</param>
    /// <param name="identity">Gives this server's ID, which origins are compared with.</param>
    /// <param name="rehomer">Points links at another server, or null when linking is not available.</param>
    /// <param name="statistics">Keeps what each scan found for the Statistics page, or null to keep nothing.</param>
    /// <param name="paths">Places split titles, or null to translate paths as they are.</param>
    /// <param name="deletions">Holds files deleted here by hand, or null to bring everything back.</param>
    /// <param name="sessions">Says which files play now, which are never replaced, or null to treat none as playing.</param>
    /// <param name="activity">Writes Activity page entries, or null to write none.</param>
    /// <param name="addresses">Brings the address in each link up to date, or null when linking is not available.</param>
    public UpdateSyncTablesTask(
        ILogger<UpdateSyncTablesTask> logger,
        IPluginConfigurationManager configManager,
        ContentSyncTableManager manager,
        ISourceServerClientFactory clientFactory,
        ILibraryManager libraryManager,
        ScanWatermarkStore watermarks,
        LinkFiles? linkFiles = null,
        Services.Connections.IdentityStore? identity = null,
        LinkRehomer? rehomer = null,
        SyncStatisticsStore? statistics = null,
        MappingPaths? paths = null,
        HandDeletionStore? deletions = null,
        MediaBrowser.Controller.Session.ISessionManager? sessions = null,
        ActivityLogger? activity = null,
        LinkAddressUpdater? addresses = null)
        : base(logger, manager, clientFactory, configManager, watermarks, statistics)
    {
        _activity = activity;
        _addresses = addresses;
        _libraryManager = libraryManager;
        _linkFiles = linkFiles;
        _localServerId = identity?.ServerId();
        _paths = paths;
        _deletions = deletions;
        _rehomer = rehomer;
        _sessions = sessions;
    }

    private readonly MediaBrowser.Controller.Session.ISessionManager? _sessions;

    private readonly ActivityLogger? _activity;

    private readonly LinkAddressUpdater? _addresses;

    /// <inheritdoc />
    protected override Task PrepareRunAsync(CancellationToken cancellationToken)
        => _addresses?.UpdateAsync(cancellationToken) ?? Task.CompletedTask;

    /// <summary>
    /// Writes an Activity page entry for folders a scan took because the source added them to a mapped library, since
    /// the files in them start to sync without anyone saving the mapping.
    /// </summary>
    /// <param name="serverName">The source's name.</param>
    /// <param name="mapping">The mapping that took them.</param>
    /// <param name="taken">The folders it took.</param>
    private void NoteTakenFolders(string serverName, LibraryMapping mapping, IReadOnlyList<string> taken)
    {
        Logger.LogInformation("{Library} on {Server} has new folders, which this server takes: {Folders}", FormatUtilities.SanitizeForLog(mapping.SourceLibraryName), FormatUtilities.SanitizeForLog(serverName), FormatUtilities.SanitizeForLog(string.Join(", ", taken)));
        if (_activity is null)
        {
            return;
        }

        var language = ServerWording.Language;
        _activity.Log(
            StolonTranslations.Get(taken.Count == 1 ? TranslationKeys.ActivityFolderTakenName : TranslationKeys.ActivityFoldersTakenName, language),
            Services.Activity.ActivityFeed.AttentionType,
            ActivityText.Sentence(StolonTranslations.Format(TranslationKeys.ActivityFoldersTakenOverview, language, string.Join(", ", taken), mapping.SourceLibraryName, serverName)));
    }

    private readonly LinkRehomer? _rehomer;

    /// <summary>
    /// Says whether a file this server already had is never replaced by the other server's.
    /// That holds in a Link library, unless the film is picked to always keep, and in any library of a server this one syncs with as an equal.
    /// </summary>
    private static bool OwnFilesStay(ContentRefreshWork source, bool picked)
        => (source.Mapping.StorageMode == StorageMode.Link && !picked) || source.Source.Server.Mode == ServerMode.Sync;

    /// <summary>
    /// What a settled row says when this server's own file is not the file the other server holds.
    /// </summary>
    private static string? OwnFileNote(ContentRefreshWork source, string localPath, long sourceSize, SyncItem? row = null)
    {
        try
        {
            return sourceSize > 0 && !FileValidationService.IsRowsFile(row ?? new SyncItem(), new FileInfo(localPath).Length, sourceSize, 0)
                ? ReasonText.Of(TranslationKeys.RowOwnFileDiffers, source.Source.Name)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Settles the removals a source names on a run that lists only what changed, each checked with the source once more and then settled as a full scan would.
    /// A copy another source covers waits for the full scan, and so does a source that names more than half its rows as removed.
    /// </summary>
    /// <inheritdoc />
    protected override Models.Queue.HintKind? SyncKind => Models.Queue.HintKind.Content;

    /// <inheritdoc />
    protected override async Task<int> ApplyReportedRemovalsAsync(IReadOnlyDictionary<string, SyncItem> existing, HashSet<string> seenKeys, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(existing);
        ArgumentNullException.ThrowIfNull(seenKeys);
        var config = ConfigManager.Configuration;
        var typedManager = (ContentSyncTableManager)Manager;
        var mappingById = MappingsByKey(config.GetPullServers(), enabledOnly: true);
        var settled = 0;
        foreach (var source in Sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ListedCleanly(source.Key) || ChangedSince(source) is not { } since)
            {
                continue;
            }

            Models.Peer.PeerChangesResponse? changes;
            try
            {
                // Reaches further back, so two clocks that disagree lose nothing.
                changes = await source.Client.GetPeerChangesAsync(since.AddMinutes(-10), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                Logger.LogDebug(ex, "{Task}: '{Server}' did not say what it removed, so removals wait for the full scan", Name, source.Name);
                continue;
            }

            // A short answer may miss removals, which wait for the full scan.
            if (changes is null || changes.RemovedItemIds.Count == 0)
            {
                continue;
            }

            var named = new HashSet<string>(changes.RemovedItemIds.Select(id => id.Replace("-", string.Empty, StringComparison.Ordinal)), StringComparer.OrdinalIgnoreCase);
            // Read again from the table, since a contested row was built without being stored.
            var stored = existing.Keys.Where(named.Contains)
                .Select(key => typedManager.GetByKey(key))
                .Where(row => row is not null)
                .Select(row => row!)
                .ToList();
            var ofServer = existing.Values.Count(row => string.Equals(row.ServerKey, source.Key, StringComparison.OrdinalIgnoreCase));
            var rows = stored
                .Where(row => string.Equals(row.ServerKey, source.Key, StringComparison.OrdinalIgnoreCase)
                    && IsInScope(row)
                    && row.Status is not (SyncStatus.Ignored or SyncStatus.Deleting)
                    && !(row.Status == SyncStatus.Pending && row.PendingType == PendingType.Deletion))
                .ToList();
            if (rows.Count == 0)
            {
                continue;
            }

            if (ofServer >= PruneGuardRows && rows.Count > ofServer * PruneFractionLimit)
            {
                Logger.LogWarning("{Task}: '{Server}' names {Count} of its {Total} rows as removed, which is left for the full scan to judge", Name, source.Name, rows.Count, ofServer);
                continue;
            }

            foreach (var row in rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    // An item put back at the same place has the same id again.
                    if (!Guid.TryParse(row.SourceItemId, out var id) || await source.Client.FindItemDetailsAsync(id, cancellationToken).ConfigureAwait(false) is not null)
                    {
                        continue;
                    }

                    if (row.StorageMode.IsLink())
                    {
                        if (_rehomer is not null && row.StorageMode == StorageMode.Link && IsGoneLink(row, mappingById))
                        {
                            await _rehomer.SettleGoneAsync(row, cancellationToken).ConfigureAwait(false);
                            settled++;
                        }
                    }
                    else if (config.DeletesMissing && !CoveredByAnotherServer(config, row)
                        && SyncStateService.ProcessMissingItem(typedManager, row, config.DeletionApproval, Logger).Changed)
                    {
                        settled++;
                    }
                }
                catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or IOException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
                {
                    Logger.LogDebug(ex, "{Task}: could not confirm that {Path} left '{Server}', so it waits for the full scan", Name, FormatUtilities.SanitizeForLog(row.SourcePath), source.Name);
                }
            }
        }

        if (settled > 0)
        {
            Logger.LogDebug("{Task}: settled {Count} row(s) for files their server says it removed", Name, settled);
        }

        return settled;
    }

    /// <summary>Says whether another source's enabled mapping covers the folder a row's file sits in.</summary>
    private static bool CoveredByAnotherServer(PluginConfiguration config, SyncItem row)
        => !string.IsNullOrEmpty(row.LocalPath)
            && config.GetPullServers().Any(server => !string.Equals(server.Key, row.ServerKey, StringComparison.OrdinalIgnoreCase)
                && server.GetEnabledLibraryMappings().Any(mapping => MappingPaths.IsUnderAny(mapping, row.LocalPath)));

    private readonly string? _localServerId;
    private readonly MappingPaths? _paths;
    private readonly HandDeletionStore? _deletions;
    private HashSet<string> _deleted = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets a source file's path here, placing a new title folder of a split mapping.
    /// </summary>
    /// <param name="source">The offer.</param>
    /// <param name="sourcePath">The file's path on the source.</param>
    /// <returns>The path here, or null when no path of a split has room.</returns>
    private string? LocalPathOf(ContentRefreshWork source, string sourcePath)
        => _paths is null
            ? PathUtilities.TranslatePath(sourcePath, source.Mapping.SourceRootFor(sourcePath), source.Mapping.LocalRootPath)
            : _paths.LocalPathFor(source.Source.Server, source.Mapping, sourcePath, MediaItemUtilities.GetItemSize(source.SourceItem));

    /// <summary>
    /// Source item ids whose offers were left out this run because the file is not the offering
    /// server's own. Same lifecycle rules as <see cref="_seenPerMapping"/>.
    /// </summary>
    private readonly HashSet<string> _notTheirs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Says who decides about a file a server offers when that server was itself given the file.
    /// A file that first came from this server, or from another server this one syncs the same folder from, is that server's to decide, and any other offer counts.
    /// </summary>
    /// <param name="config">The plugin settings, for the configured sources.</param>
    /// <param name="localServerId">This server's id.</param>
    /// <param name="offeringKey">The key of the server entry making the offer.</param>
    /// <param name="originServerId">The id of the server the file first came from, or empty.</param>
    /// <param name="localPath">Where the file would sit here.</param>
    /// <param name="answered">Whether a server entry answered this run, or null when that is not known.</param>
    /// <returns>The name of the server that decides, or null when the offer counts.</returns>
    public static string? DecidedElsewhere(PluginConfiguration config, string? localServerId, string offeringKey, string? originServerId, string localPath, Func<string, bool>? answered = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        if (string.IsNullOrEmpty(originServerId))
        {
            return null;
        }

        if (SameServer(originServerId, localServerId))
        {
            return ReasonText.Of(TranslationKeys.ServerThisServer);
        }

        foreach (var server in config.GetPullServers())
        {
            if (string.Equals(server.Key, offeringKey, StringComparison.OrdinalIgnoreCase)
                || !SameServer(originServerId, server.PeerId)
                || (answered is not null && !answered(server.Key)))
            {
                continue;
            }

            if (server.GetEnabledLibraryMappings().Any(mapping => MappingPaths.IsUnderAny(mapping, localPath)))
            {
                return server.DisplayName;
            }
        }

        return null;
    }

    private static bool SameServer(string? a, string? b)
        => !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b)
            && string.Equals(a.Replace("-", string.Empty, StringComparison.Ordinal), b.Replace("-", string.Empty, StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Says whether a row's offer was left out this run and the row records no origin.
    /// Nothing says this server was given the file, so the row and the file are left as they are.
    /// </summary>
    private bool KeptAsItIs(SyncItem row) => _notTheirs.Contains(row.SourceItemId) && string.IsNullOrEmpty(row.OriginServerId);

    /// <inheritdoc />
    protected override async Task<List<ContentRefreshWork>> DropOffersNotTheirsAsync(List<ContentRefreshWork> items, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        var config = ConfigManager.Configuration;
        var kept = new List<ContentRefreshWork>(items.Count);
        var converted = new Dictionary<ContentRefreshWork, PeerCopy>(ReferenceEqualityComparer.Instance);
        foreach (var item in items)
        {
            var path = item.SourceItem.Path;
            PeerCopy? copy = null;
            if (!string.IsNullOrEmpty(path) && item.SourceItem.Id.HasValue)
            {
                copy = await item.Source.Client.CopyAtAsync(path, cancellationToken).ConfigureAwait(false);
            }

            var origin = copy?.OriginServerId;

            // In a Link library every holder's offer counts, so only copies are checked.
            if (origin is not null
                && AlwaysKeep.StorageFor(item.Mapping, path) != StorageMode.Link
                && LocalPathOf(item, path!) is { } here
                && DecidedElsewhere(config, _localServerId, item.Source.Key, origin, here, ListedCleanly) is { } decider)
            {
                _notTheirs.Add(item.SourceItem.Id!.Value.ToString("N", CultureInfo.InvariantCulture));
                Logger.LogDebug("Left out {Path} offered by '{Server}': the file first came from {Decider}, which decides about it", FormatUtilities.SanitizeForLog(path), item.Source.Name, ReasonText.English(decider));
                continue;
            }

            kept.Add(item);
            if (copy?.Converted == true)
            {
                converted[item] = copy;
            }
        }

        kept = DropCoveredConversions(kept, converted);
        if (kept.Count < items.Count)
        {
            Logger.LogDebug("{Task}: {Count} file(s) offered by a server that was given them were left to the server they first came from", Name, items.Count - kept.Count);
        }

        return KeepOneFolderPerFilm(kept);
    }

    /// <summary>
    /// Keeps one folder of a film that two connections offer under different folder names, picked by the mapping's version rule.
    /// </summary>
    private List<ContentRefreshWork> KeepOneFolderPerFilm(List<ContentRefreshWork> offers)
    {
        SyncItem? HeldAt(ContentRefreshWork offer) => LocalPathOf(offer, offer.SourceItem.Path!) is { } here ? (Manager as ContentSyncTableManager)?.GetHoldingPath(here) : null;
        var now = DateTime.UtcNow;
        var playing = PlayingPaths();
        var dropped = FilmFoldersToDrop(offers, HeldAt, now, playing);
        dropped.UnionWith(VersionsOverTheLimit(offers.Where(o => !dropped.Contains(o)).ToList(), HeldAt, now, playing));
        if (dropped.Count > 0)
        {
            Logger.LogDebug("{Task}: {Count} file(s) of films another connection offers under another folder name were left out by the version rule", Name, dropped.Count);
        }

        return dropped.Count == 0 ? offers : offers.Where(o => !dropped.Contains(o)).ToList();
    }

    /// <summary>
    /// Finds the offers of films that two connections offer under different folder names and that lose to the mapping's version rule.
    /// A film matches by its provider IDs, so <c>Dune (2021)</c> and <c>Dune (2021) [tmdbid-438631]</c> are one film here.
    /// </summary>
    /// <param name="offers">Every offer, highest ranked connection first.</param>
    /// <param name="heldAt">Finds the row this server holds where an offer would land, or null.</param>
    /// <param name="now">The current time.</param>
    /// <param name="playing">The paths of files that play here now, which are never replaced, or null for none.</param>
    /// <returns>The offers to leave out.</returns>
    public static HashSet<ContentRefreshWork> FilmFoldersToDrop(IReadOnlyList<ContentRefreshWork> offers, Func<ContentRefreshWork, SyncItem?> heldAt, DateTime now, IReadOnlySet<string>? playing = null)
    {
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(heldAt);
        var dropped = new HashSet<ContentRefreshWork>();
        var films = offers
            .Where(o => o.SourceItem.Type == BaseItemDto_Type.Movie && !string.IsNullOrEmpty(o.SourceItem.Path))
            .Select(o => (Offer: o, Key: TitleMatch.FilmKey(RenameMatcher.ProviderIds(o.SourceItem)), Folder: PathPlacement.TitleFolder(o.Mapping.SourceRootFor(o.SourceItem.Path!), o.SourceItem.Path!)))
            .Where(x => x.Key is not null && x.Folder is not null)
            .GroupBy(x => x.Offer.Mapping.LocalLibraryId + "|" + x.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var film in films)
        {
            var byFolder = film.GroupBy(x => x.Offer.Source.Key + "|" + x.Folder, StringComparer.OrdinalIgnoreCase).ToList();
            if (byFolder.Select(f => f.First().Offer.Source.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() < 2)
            {
                continue;
            }

            var offered = film.Select(x => x.Offer).ToList();
            var keep = VersionChooser.Choose(offered[0].Mapping.VersionRule, offered.Select((offer, rank) => Candidate(offer, rank, heldAt(offer), playing, now)).ToList(), 1, now);
            var winner = keep.Count == 0 ? null : offered.FirstOrDefault(o => CandidateId(o) == keep[0]);
            if (winner is null)
            {
                continue;
            }

            var winningFolder = byFolder.First(f => f.Any(x => ReferenceEquals(x.Offer, winner))).Key;
            foreach (var x in byFolder.Where(f => !string.Equals(f.Key, winningFolder, StringComparison.OrdinalIgnoreCase)).SelectMany(f => f))
            {
                dropped.Add(x.Offer);
            }
        }

        return dropped;
    }

    /// <summary>
    /// Finds the versions of a film beyond its mapping's Versions per title, the weakest by the version rule.
    /// A mapping left at As it came keeps every version.
    /// </summary>
    /// <param name="offers">Every offer still kept.</param>
    /// <param name="heldAt">Finds the row this server holds where an offer would land, or null.</param>
    /// <param name="now">The current time.</param>
    /// <param name="playing">The paths of files that play here now, which are never replaced, or null for none.</param>
    /// <returns>The offers to leave out.</returns>
    public static HashSet<ContentRefreshWork> VersionsOverTheLimit(IReadOnlyList<ContentRefreshWork> offers, Func<ContentRefreshWork, SyncItem?> heldAt, DateTime now, IReadOnlySet<string>? playing = null)
    {
        ArgumentNullException.ThrowIfNull(offers);
        ArgumentNullException.ThrowIfNull(heldAt);
        var dropped = new HashSet<ContentRefreshWork>();
        var titles = offers
            .Where(o => o.Mapping.VersionsPerTitle > 0 && o.SourceItem.Type == BaseItemDto_Type.Movie && !string.IsNullOrEmpty(o.SourceItem.Path))
            .Select(o => (Offer: o, Folder: PathPlacement.TitleFolder(o.Mapping.SourceRootFor(o.SourceItem.Path!), o.SourceItem.Path!)))
            .Where(x => x.Folder is not null)
            .GroupBy(x => x.Offer.Mapping.LocalLibraryId + "|" + x.Folder, StringComparer.OrdinalIgnoreCase);
        foreach (var title in titles)
        {
            var offered = title.Select(x => x.Offer).ToList();
            var slots = offered[0].Mapping.VersionsPerTitle;
            if (offered.Count <= slots)
            {
                continue;
            }

            var keep = VersionChooser.Choose(offered[0].Mapping.VersionRule, offered.Select((offer, rank) => Candidate(offer, rank, heldAt(offer), playing, now)).ToList(), slots, now).ToHashSet(StringComparer.Ordinal);
            dropped.UnionWith(offered.Where(o => !keep.Contains(CandidateId(o))));
        }

        return dropped;
    }

    private readonly LinkFiles? _linkFiles;

    /// <summary>
    /// Whether each server offers links, asked once per run and only for a server with a Link mapping.
    /// </summary>
    private readonly ConcurrentDictionary<string, Task<bool>> _linkingOffered = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What each server last answered about links, kept across runs, and the copy this run started with.
    /// A server's scope carries the starting answer, so the run after a server starts offering links lists it in full.
    /// </summary>
    private readonly ConcurrentDictionary<string, bool> _linkingKnown = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, bool> _linkingAtStart = new(StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    protected override string ScopeOfSource(ScanSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Server.GetEnabledLibraryMappings().Any(m => m.StorageMode == StorageMode.Link))
        {
            return string.Empty;
        }

        return _linkingAtStart.TryGetValue(source.Key, out var offered) && offered ? "links" : "no-links";
    }

    /// <summary>Says whether this run asked a server for links and was told no, or got no answer.</summary>
    /// <param name="sourceKey">The server's entry key.</param>
    /// <returns><c>true</c> when the server did not offer links.</returns>
    internal bool LinkingRefusedBy(string sourceKey)
        => _linkingKnown.TryGetValue(sourceKey, out var offered) && !offered;

    /// <summary>Asks a server once for each run whether it offers links.</summary>
    private Task<bool> LinkingOfferedAsync(ScanSource source, CancellationToken cancellationToken)
        => _linkingOffered.GetOrAdd(source.Key, async _ =>
        {
            var offered = await AskLinkingAsync(source, cancellationToken).ConfigureAwait(false);
            _linkingKnown[source.Key] = offered;
            return offered;
        });

    /// <summary>Asks a server whether it offers links, and takes no answer as no.</summary>
    private async Task<bool> AskLinkingAsync(ScanSource source, CancellationToken cancellationToken)
    {
        try
        {
            var capabilities = await source.Client.GetPeerCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
            if (capabilities?.Features?.Contains(LinkFeature.Name, StringComparer.OrdinalIgnoreCase) == true)
            {
                return true;
            }

            Logger.LogWarning("{Task}: '{Server}' does not offer links, so files new to a Link mapping wait until Zooid there allows linking for this server", Name, source.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "{Task}: could not ask '{Server}' whether it offers links, so files new to a Link mapping wait", Name, source.Name);
        }

        return false;
    }

    /// <inheritdoc />
    protected override bool SupportsIncremental => true;

    /// <inheritdoc />
    protected override string ScopeSettings
    {
        get
        {
            var config = ConfigManager.Configuration;
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                config.DownloadNewContentMode,
                config.ReplaceExistingContentMode,
                config.DeletionApproval,
                config.DetectUpdatedFiles
            });
        }
    }

    /// <inheritdoc />
    public override string Name => ServerWording.Get(TranslationKeys.TaskScanContent);

    /// <inheritdoc />
    public override string Key => "ZooidUpdateTables";

    /// <inheritdoc />
    public override string Description => ServerWording.Get(TranslationKeys.TaskScanContentDescription);

    /// <inheritdoc />
    public override string Category => ServerWording.Get(TranslationKeys.LabelContentSync);

    /// <inheritdoc />
    protected override string ModuleMutexKey => "Content";

    /// <inheritdoc />
    protected override bool IsSwitchedOn()
    {
        var config = ConfigManager.Configuration;
        if (!config.EnableContentSync) return false;
        if (config.GetPullServers().Count == 0) return false;
        return config.GetEnabledLibraryMappings().Count > 0;
    }

    /// <summary>
    /// Resets the state kept for a run.
    /// It is reset once for each run and not for each server, since the counts add up across every connected server.
    /// </summary>
    /// <inheritdoc />
    protected override void OnRunStarting()
    {
        _seenPerMapping.Clear();
        _scopeForRun = null;
        _notTheirs.Clear();
        ResetConversions();
        _blacklistExcludedByMapping.Clear();
        _linkingOffered.Clear();
        _linkingAtStart = new Dictionary<string, bool>(_linkingKnown, StringComparer.OrdinalIgnoreCase);
        _deleted = _deletions?.All() ?? new HashSet<string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Lists one server's items for every enabled mapping.
    /// A whitelist resolves each entry on its own and expands folders to their leaves, and any other filter fetches the whole library and drops what the blacklist names.
    /// </summary>
    /// <inheritdoc />
    protected override async Task<IList<ContentRefreshWork>> GetListAsync(ScanSource source, IProgress<double> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(progress);

        var config = ConfigManager.Configuration;
        var client = source.Client;
        var enabledMappings = source.Server.GetEnabledLibraryMappings();

        // A server that cannot say which files it was given fails its listing here.
        await client.OriginOfAsync("/", cancellationToken).ConfigureAwait(false);
        // The library's folders are read first, so a folder the source added is taken by this scan.
        var relearned = await LearnSourceFoldersAsync(client, enabledMappings, cancellationToken, (mapping, taken) => NoteTakenFolders(source.Name, mapping, taken)).ConfigureAwait(false);
        foreach (var mapping in relearned)
        {
            Logger.LogDebug("{Library} on {Server} has the folders {Folders}", mapping.SourceLibraryName, source.Name,
                FormatUtilities.SanitizeForLog(string.Join(", ", mapping.SourceFolders ?? new List<string>())));
        }

        if (relearned.Count > 0)
        {
            ConfigManager.SaveConfiguration();
        }

        var libraryCounts = new Dictionary<string, int>(enabledMappings.Count);
        var totalExpected = 0;
        foreach (var mapping in enabledMappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(mapping.SourceLibraryId, out var sourceLibraryId))
            {
                continue;
            }

            if (mapping.FilterMode == LibraryFilterMode.Whitelist)
            {
                // A whitelist's count is not known up front, so its progress is coarse.
                libraryCounts[mapping.SourceLibraryId] = 0;
                continue;
            }

            try
            {
                var count = await client.GetLibraryItemCountAsync(sourceLibraryId, cancellationToken).ConfigureAwait(false);
                libraryCounts[mapping.SourceLibraryId] = count;
                totalExpected += count;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                Logger.LogDebug(ex, "Failed to fetch item count for {Library}. Progress for this library will be coarse", mapping.SourceLibraryName);
            }
        }

        progress.Report(totalExpected > 0 ? 1 : 50);

        var work = new List<ContentRefreshWork>();
        var fetched = 0;

        foreach (var mapping in enabledMappings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(mapping.SourceLibraryId, out var sourceLibraryId))
            {
                Logger.LogWarning("Invalid source library ID '{LibraryId}' in mapping for {LibraryName}, skipping",
                    mapping.SourceLibraryId, mapping.SourceLibraryName);
                continue;
            }

            if (mapping.FilterMode == LibraryFilterMode.Whitelist)
            {
                var rawItems = mapping.FilteredItems ?? new List<FilteredItem>();
                var ids = new List<Guid>(rawItems.Count);
                var droppedIds = 0;
                foreach (var fi in rawItems)
                {
                    if (Guid.TryParse(fi.ItemId, out var g))
                    {
                        ids.Add(g);
                    }
                    else
                    {
                        droppedIds++;
                    }
                }

                if (droppedIds > 0)
                {
                    Logger.LogWarning(
                        "{Library} whitelist has {Count} unparseable ID(s), those entries will not sync until corrected",
                        mapping.SourceLibraryName, droppedIds);
                }

                if (ids.Count == 0)
                {
                    Logger.LogDebug(
                        "{Library} is in whitelist mode but FilteredItems is empty, nothing to fetch",
                        mapping.SourceLibraryName);
                    RecordMappingSeen(source.Key, mapping.SourceLibraryId, -1);
                    continue;
                }

                var seen = new HashSet<Guid>();
                var collected = 0;
                var pathless = 0;
                var outsideRoot = 0;
                foreach (var whitelistedId in ids)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    List<BaseItemDto> leaves;
                    try
                    {
                        leaves = await client.GetWhitelistedItemLeavesAsync(whitelistedId, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        // One failed entry skips the prune, and the remaining entries are still read.
                        MarkSourceUnavailable(ReasonText.Of(TranslationKeys.RunAllowListUnread, mapping.SourceLibraryName));
                        Logger.LogWarning(ex,
                            "Whitelist lookup failed for ID {Id} in {Library}. Continuing with remaining entries",
                            whitelistedId, mapping.SourceLibraryName);
                        continue;
                    }

                    foreach (var item in leaves)
                    {
                        if (!item.Id.HasValue || !seen.Add(item.Id.Value))
                        {
                            continue;
                        }

                        // Pathless leaves must not count as seen, or a source that sends no paths prunes everything.
                        if (string.IsNullOrEmpty(item.Path))
                        {
                            pathless++;
                            continue;
                        }

                        // A collection can hold items from other libraries, which belong to another mapping.
                        if ((mapping.SourceFolders is { Count: > 0 } || mapping.SourceRoots().Count > 0) && !mapping.HoldsSourcePath(item.Path))
                        {
                            outsideRoot++;
                            continue;
                        }

                        // A link on the peer is not a file to copy.
                        if (client.IsPeerLink(item.Id) || IsStrm(item))
                        {
                            continue;
                        }

                        work.Add(new ContentRefreshWork(source, mapping, item));
                        AddOtherVersions(work, source, mapping, item);
                        collected++;
                        fetched++;
                        if (totalExpected > 0)
                        {
                            progress.Report(Math.Min(100, 100.0 * fetched / totalExpected));
                        }
                    }
                }

                if (pathless > 0)
                {
                    Logger.LogWarning(
                        "{Library}: {Count} whitelisted leaf item(s) came back without a file path and were skipped, as items with no file on the source do",
                        mapping.SourceLibraryName, pathless);
                }

                if (outsideRoot > 0)
                {
                    Logger.LogInformation(
                        "{Library}: {Count} whitelisted leaf item(s) live outside this mapping's source root and were skipped, to sync them, whitelist the same entry under a mapping for their library",
                        mapping.SourceLibraryName, outsideRoot);
                }

                Logger.LogDebug(
                    "{Library} whitelist resolved to {Count} leaf item(s) from {WhitelistCount} whitelisted entry/entries",
                    mapping.SourceLibraryName,
                    collected,
                    ids.Count);

                RecordMappingSeen(source.Key, mapping.SourceLibraryId, collected);
                continue;
            }

            // Blacklisted containers are expanded to ids, since a path filter cannot see membership.
            var excludedThisMapping = 0;
            if (mapping.FilterMode == LibraryFilterMode.Blacklist && mapping.FilteredItems != null)
            {
                var mappingExcluded = _blacklistExcludedByMapping.TryGetValue(MapKey(source.Key, mapping.SourceLibraryId), out var existingSet)
                    ? existingSet
                    : (_blacklistExcludedByMapping[MapKey(source.Key, mapping.SourceLibraryId)] = new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                var failedExpansion = false;
                foreach (var fi in mapping.FilteredItems)
                {
                    var isContainer = string.Equals(fi.Type, "BoxSet", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(fi.Type, "Playlist", StringComparison.OrdinalIgnoreCase);
                    if (!isContainer || !Guid.TryParse(fi.ItemId, out var blacklistedCollectionId))
                    {
                        continue;
                    }

                    try
                    {
                        var members = await client.GetWhitelistedItemLeavesAsync(blacklistedCollectionId, cancellationToken).ConfigureAwait(false);
                        foreach (var member in members)
                        {
                            if (member.Id.HasValue
                                && mappingExcluded.Add(member.Id.Value.ToString("N", CultureInfo.InvariantCulture)))
                            {
                                excludedThisMapping++;
                            }
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                    {
                        MarkSourceUnavailable(ReasonText.Of(TranslationKeys.RunBlockListUnread, fi.Name, mapping.SourceLibraryName));
                        Logger.LogWarning(ex,
                            "Blacklisted container {Id} in {Library} could not be expanded. Skipping this mapping's discovery so excluded items aren't synced",
                            fi.ItemId, mapping.SourceLibraryName);
                        failedExpansion = true;
                        break;
                    }
                }

                // Fetching without the exclusions would sync everything the operator left out.
                if (failedExpansion)
                {
                    continue;
                }

                if (excludedThisMapping > 0)
                {
                    Logger.LogDebug(
                        "{Library}: {Count} item(s) excluded via blacklisted collection(s)/playlist(s)",
                        mapping.SourceLibraryName, excludedThisMapping);
                }
            }

            var workBefore = work.Count;
            var outcome = await PaginatedFetchUtility.FetchAllPagesAsync(
                fetchPage: (startIndex, batchSize, ct) => client.GetLibraryItemsAsync(sourceLibraryId, startIndex, batchSize, ChangedSince(source), ct),
                processItem: (item, _) =>
                {
                    if (item.Id.HasValue
                        && IsBlacklistExcluded(source.Key, mapping.SourceLibraryId, item.Id.Value.ToString("N", CultureInfo.InvariantCulture)))
                    {
                        return Task.FromResult(false);
                    }

                    if (client.IsPeerLink(item.Id) || IsStrm(item))
                    {
                        return Task.FromResult(false);
                    }

                    // A mapping that knows its library's folders takes only the files in the ones it does not leave out.
                    if (mapping.SourceFolders is { Count: > 0 } && !mapping.HoldsSourcePath(item.Path))
                    {
                        return Task.FromResult(false);
                    }

                    work.Add(new ContentRefreshWork(source, mapping, item));
                    AddOtherVersions(work, source, mapping, item);
                    return Task.FromResult(true);
                },
                libraryName: mapping.SourceLibraryName,
                sourceRootFor: mapping.SourceRootFor,
                filterMode: mapping.FilterMode,
                filteredItems: mapping.FilteredItems,
                logger: Logger,
                cancellationToken: cancellationToken,
                onItemProcessed: () =>
                {
                    fetched++;
                    if (totalExpected > 0)
                    {
                        progress.Report(Math.Min(100, 100.0 * fetched / totalExpected));
                    }
                }).ConfigureAwait(false);

            if (!outcome.CompletedFully)
            {
                MarkSourceUnavailable(ReasonText.Of(TranslationKeys.RunLibraryUnread, mapping.SourceLibraryName));
            }

            RecordMappingSeen(source.Key, mapping.SourceLibraryId, work.Count - workBefore);
        }

        progress.Report(100);
        foreach (var (kept, dropped) in SameFileInTwoFolders(work))
        {
            Logger.LogWarning(
                "{Path} and {Other} name the same file here, since two folders of the library hold it. Only the first is synced",
                FormatUtilities.SanitizeForLog(kept.SourceItem.Path),
                FormatUtilities.SanitizeForLog(dropped.SourceItem.Path));
            work.Remove(dropped);
        }

        return work;
    }

    /// <summary>
    /// Reads the folders of each mapped library from the source and stores them on its mappings. A library the source
    /// does not list, or a source that cannot be read, keeps the folders it was saved with.
    /// </summary>
    /// <param name="client">The client for the server being scanned.</param>
    /// <param name="mappings">Its mappings, changed in place.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <param name="onTaken">Called with each mapping that took a folder the source added, and those folders.</param>
    /// <returns>The mappings whose folders changed.</returns>
    public static async Task<IReadOnlyList<LibraryMapping>> LearnSourceFoldersAsync(SourceServerClient client, IReadOnlyList<LibraryMapping> mappings, CancellationToken cancellationToken, Action<LibraryMapping, IReadOnlyList<string>>? onTaken = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(mappings);
        var changed = new List<LibraryMapping>();
        if (mappings.Count == 0)
        {
            return changed;
        }

        var libraries = await client.GetLibrariesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var mapping in mappings)
        {
            var library = libraries.FirstOrDefault(l => SameLibrary(l.ItemId, mapping.SourceLibraryId));
            if (library is not null && mapping.LearnSourceFolders(library.Locations, out var taken))
            {
                changed.Add(mapping);
                if (taken.Count > 0)
                {
                    onTaken?.Invoke(mapping, taken);
                }
            }
        }

        return changed;
    }

    // Library ids are compared as GUIDs, since the source and the config may write them with or without dashes.
    private static bool SameLibrary(string? a, string? b)
        => Guid.TryParse(a, out var left) && Guid.TryParse(b, out var right)
            ? left == right
            : string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Finds the offers of a mapping that takes several folders on the source whose files sit at the same path under two of
    /// them, which would name one file here. The one under the folder listed first is kept.
    /// </summary>
    /// <param name="work">The offers a scan listed.</param>
    /// <returns>Each pair of the offer kept and the offer left out.</returns>
    public static IReadOnlyList<(ContentRefreshWork Kept, ContentRefreshWork Dropped)> SameFileInTwoFolders(IReadOnlyList<ContentRefreshWork> work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var pairs = new List<(ContentRefreshWork, ContentRefreshWork)>();
        var seen = new Dictionary<string, (ContentRefreshWork Offer, int Folder)>(StringComparer.OrdinalIgnoreCase);
        foreach (var offer in work.Where(w => w.Mapping.SourceRoots().Count > 1 && !string.IsNullOrEmpty(w.SourceItem.Path)))
        {
            var roots = offer.Mapping.SourceRoots();
            var root = offer.Mapping.SourceRootFor(offer.SourceItem.Path);
            var relative = PathUtilities.RelativeTo(root, offer.SourceItem.Path!, StringComparison.OrdinalIgnoreCase)?.TrimStart('/') ?? PathUtilities.ForwardSlashes(offer.SourceItem.Path!);
            var key = offer.Source.Key + "|" + offer.Mapping.SourceLibraryId + "|" + offer.Mapping.LocalLibraryId + "|" + relative;
            var folder = roots.ToList().FindIndex(r => string.Equals(r, root, StringComparison.OrdinalIgnoreCase));
            if (!seen.TryGetValue(key, out var first))
            {
                seen[key] = (offer, folder);
            }
            else if (folder < first.Folder)
            {
                pairs.Add((offer, first.Offer));
                seen[key] = (offer, folder);
            }
            else
            {
                pairs.Add((first.Offer, offer));
            }
        }

        return pairs;
    }

    /// <inheritdoc />
    protected override Task<SyncItem?> BuildRecordAsync(
        ContentRefreshWork source,
        IReadOnlyDictionary<string, SyncItem> existing,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var sourcePath = source.SourceItem.Path;
        if (string.IsNullOrEmpty(sourcePath))
        {
            return Task.FromResult<SyncItem?>(null);
        }

        // A peer's own link is not a file to copy, however it arrived.
        if (source.Source.Client.IsPeerLink(source.SourceItem.Id) || IsStrm(source.SourceItem))
        {
            return Task.FromResult<SyncItem?>(null);
        }

        var sourceItemId = source.SourceItem.Id!.Value.ToString("N", CultureInfo.InvariantCulture);
        var sourceSize = MediaItemUtilities.GetItemSize(source.SourceItem);
        var sourceCreateDate = source.SourceItem.DateCreated?.DateTime ?? DateTime.UtcNow;
        existing.TryGetValue(sourceItemId, out var existingItem);
        var localPath = LocalPathOf(source, sourcePath);
        if (localPath is null)
        {
            Logger.LogInformation("No path of the split for {Library} has room for {Path}. It waits until one does", FormatUtilities.SanitizeForLog(source.Mapping.LocalLibraryName), FormatUtilities.SanitizeForLog(sourcePath));
            var waitAt = existingItem?.LocalPath ?? PathUtilities.TranslatePath(sourcePath, source.Mapping.SourceRootFor(sourcePath), source.Mapping.LocalRootPath);
            return Task.FromResult<SyncItem?>(existingItem?.Status == SyncStatus.Synced
                ? existingItem
                : BuildWaiting(source.Mapping, source.SourceItem, sourceItemId, sourceSize, sourceCreateDate, waitAt, existingItem, NoRoomReason));
        }

        // A title that waited for room is taken as a new offer once a path has room.
        if (existingItem is { Status: SyncStatus.Ignored } && ReasonText.Is(existingItem.Reason, TranslationKeys.RowNoRoom))
        {
            existingItem.Status = SyncStatus.Pending;
            existingItem.Reason = null;
        }

        var storage = AlwaysKeep.StorageFor(source.Mapping, sourcePath);
        var picked = source.Mapping.StorageMode == StorageMode.Link && storage == StorageMode.Copy;

        // A file a user deleted here by hand stays away until a user queues it again.
        if (HandDeletedRoot(source.Mapping, localPath) is { } deletedUnder)
        {
            if (existingItem?.Status != SyncStatus.Queued)
            {
                existingItem?.ClearConversion();
                return Task.FromResult<SyncItem?>(BuildWaiting(source.Mapping, source.SourceItem, sourceItemId, sourceSize, sourceCreateDate, localPath, existingItem, HandDeletedReason));
            }

            _deletions!.Forget(deletedUnder, HandDeletionObserver.KeyOf(deletedUnder, localPath)!);
        }

        // A converted copy of the title is taken over, so no second file arrives beside it.
        var originalPath = localPath;
        if (existingItem is null)
        {
            existingItem = TakeOver(source, sourceItemId, localPath, out var leave);
            if (leave)
            {
                return Task.FromResult<SyncItem?>(null);
            }
        }
        else if (existingItem is { IsConverted: true, Status: not SyncStatus.Ignored } && !MayTakeOver(existingItem, source, toOriginal: true))
        {
            Logger.LogDebug("Passed over {Path}: its id belongs to a converted copy from another server, which is away", FormatUtilities.SanitizeForLog(sourcePath));
            return Task.FromResult<SyncItem?>(null);
        }

        // The row of a converted copy keeps the copy's own extension.
        if (existingItem is { IsConverted: true, LocalPath.Length: > 0 })
        {
            localPath = LinkPaths.StemOf(localPath) + Path.GetExtension(existingItem.LocalPath);
        }

        // Two servers can report the same id, so another server's row is left alone.
        if (existingItem is not null && !_takeovers.ContainsKey(sourceItemId) && BelongsToAnotherServer(existingItem, source.Source.Key, localPath))
        {
            Logger.LogDebug("Skipped {Path}: its id is already tracked for another server at {LocalPath}", FormatUtilities.SanitizeForLog(sourcePath), FormatUtilities.SanitizeForLog(existingItem.LocalPath));
            return Task.FromResult<SyncItem?>(null);
        }

        var config = ConfigManager.Configuration;

        // A crashed replacement leaves the file set aside, so it is put back.
        if (existingItem != null
            && existingItem.StorageMode == StorageMode.Copy
            && !string.IsNullOrEmpty(existingItem.LocalPath)
            && !File.Exists(existingItem.LocalPath))
        {
            ReplacementRecovery.Restore(existingItem.LocalPath, Logger);
        }

        // A link whose .strm is gone is not a removed file.
        if (existingItem != null
            && existingItem.Status == SyncStatus.Synced
            && !existingItem.StorageMode.IsLink()
            && !string.IsNullOrEmpty(existingItem.LocalPath)
            && !File.Exists(existingItem.LocalPath))
        {
            if (config.DeletesMissing
                && !File.Exists(existingItem.LocalPath))
            {
                return Task.FromResult<SyncItem?>(null);
            }
        }

        // A copy stays a copy whatever the mapping says, and only video and songs are linked.
        if (_linkFiles is not null
            && (existingItem?.StorageMode ?? (CanLink(source) ? storage : StorageMode.Copy)).IsLink()
            && LinkPaths.LinkPathFor(localPath) is { } linkPath)
        {
            if (existingItem != null)
            {
                var promote = storage == StorageMode.Copy ? config.DownloadNewContentMode : (ApprovalMode?)null;
                var link = LinkStateService.ProcessExistingLink(existingItem, sourcePath, sourceSize, sourceCreateDate, linkPath, _linkFiles, Logger, promote);
                if (link.StorageMode == StorageMode.Promoting && picked && link.Kept != KeptReason.Hand)
                {
                    link.Kept = KeptReason.Pick;
                }

                return Task.FromResult(Stamp(link, source));
            }

            // A real copy already at the name wins, and is tracked as a copy.
            if (!File.Exists(localPath))
            {
                return NewLinkAsync(source, sourceItemId, sourcePath, sourceSize, sourceCreateDate, linkPath, config.DownloadNewContentMode, cancellationToken);
            }
        }

        // A kept copy turning back into a link waits for the download run.
        if (existingItem is { StorageMode: StorageMode.Unkeeping })
        {
            if (picked)
            {
                existingItem.StorageMode = StorageMode.Copy;
                existingItem.Kept = KeptReason.Pick;
                existingItem.Status = SyncStatus.Synced;
                existingItem.StatusDate = DateTime.UtcNow;
            }

            return Task.FromResult(Stamp(existingItem, source));
        }

        // Between equals this server's own file stays, and the row says when they differ.
        if (existingItem is { Kept: KeptReason.Own, StorageMode: StorageMode.Copy, Status: SyncStatus.Synced or SyncStatus.Pending }
            && OwnFilesStay(source, picked) && File.Exists(localPath))
        {
            existingItem.SourcePath = sourcePath;
            existingItem.SourceSize = sourceSize;
            existingItem.Status = SyncStatus.Synced;
            existingItem.PendingType = null;
            existingItem.Reason = OwnFileNote(source, localPath, sourceSize, existingItem);
            return Task.FromResult(Stamp(existingItem, source));
        }

        if (existingItem != null)
        {
            var updated = SyncStateService.ProcessExistingItem(
                existingItem,
                sourcePath,
                sourceSize,
                sourceCreateDate,
                localPath,
                config.ReplaceExistingContentMode,
                config.DetectUpdatedFiles,
                0,
                Logger);
            if (updated is not null)
            {
                Unkeep(updated, source, picked, localPath);
            }

            return Task.FromResult(Stamp(updated, source));
        }

        var fresh = SyncStateService.ProcessNewItem(
            source.Mapping,
            sourceItemId,
            sourcePath,
            sourceSize,
            sourceCreateDate,
            localPath,
            config.DownloadNewContentMode,
            config.ReplaceExistingContentMode,
            0);
        // A file here before any row is this server's own and stays.
        if (fresh is not null && OwnFilesStay(source, picked) && File.Exists(localPath))
        {
            fresh.Status = SyncStatus.Synced;
            fresh.PendingType = null;
            fresh.Kept = KeptReason.Own;
            fresh.Reason = OwnFileNote(source, localPath, sourceSize);
        }
        else if (fresh is { Status: SyncStatus.Synced })
        {
            fresh.Kept = KeptReason.Own;
        }
        else if (fresh is not null && picked)
        {
            fresh.Kept = KeptReason.Pick;
        }
        else if (fresh is not null)
        {
            return AdoptConvertedAsync(fresh, source, originalPath, cancellationToken);
        }

        return Task.FromResult(Stamp(fresh, source));
    }

    /// <summary>
    /// Records a copy in a Link mapping that a pick covers as kept by that pick, and queues it to become a link again once no pick covers it.
    /// A copy kept by hand stays until it is turned back by hand.
    /// </summary>
    private void Unkeep(SyncItem row, ContentRefreshWork source, bool picked, string localPath)
    {
        if (source.Mapping.StorageMode != StorageMode.Link || row.StorageMode != StorageMode.Copy)
        {
            return;
        }

        if (picked)
        {
            if (row.Kept == KeptReason.None)
            {
                row.Kept = KeptReason.Pick;
            }

            return;
        }

        if (row.Kept == KeptReason.Pick
            && row.Status == SyncStatus.Synced
            && _linkFiles is not null
            && CanLink(source)
            && LinkPaths.LinkPathFor(localPath) is not null
            && File.Exists(localPath))
        {
            row.StorageMode = StorageMode.Unkeeping;
            row.Status = SyncStatus.Queued;
            row.PendingType = null;
            row.StatusDate = DateTime.UtcNow;
            row.RetryCount = 0;
            row.Reason = null;
        }
    }

    /// <summary>Whether a source item can be held as a link in the library its mapping fills. The library's type is read only for a song.</summary>
    private bool CanLink(ContentRefreshWork source)
        => LinkPaths.CanLink(source.SourceItem, LinkPaths.IsLinkableSong(source.SourceItem) && MusicLibraries.Holds(_libraryManager, source.Mapping.LocalLibraryId));

    /// <summary>Builds the row for a new link, or nothing when the server does not offer links.</summary>
    private async Task<SyncItem?> NewLinkAsync(ContentRefreshWork source, string sourceItemId, string sourcePath, long sourceSize, DateTime sourceCreateDate, string linkPath, ApprovalMode downloadMode, CancellationToken cancellationToken)
    {
        if (!await LinkingOfferedAsync(source.Source, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return Stamp(LinkStateService.ProcessNewLink(source.Mapping, sourceItemId, sourcePath, sourceSize, sourceCreateDate, linkPath, downloadMode, _linkFiles!), source);
    }

    /// <summary>
    /// Adds every other version of a film in a Link mapping, so a user the source refuses one version can play another.
    /// A version outside the mapping's root is passed over, and a Copy mapping copies the first version only.
    /// </summary>
    /// <param name="work">The work list the other versions are added to.</param>
    /// <param name="source">The server the item came from.</param>
    /// <param name="mapping">The library mapping the item belongs to.</param>
    /// <param name="item">The film as the source reports it.</param>
    internal static void AddOtherVersions(List<ContentRefreshWork> work, ScanSource source, LibraryMapping mapping, BaseItemDto item)
    {
        if (mapping.StorageMode != StorageMode.Link)
        {
            return;
        }

        foreach (var version in LinkPaths.OtherVersions(item))
        {
            // A whitelist admits the film with its versions, and a blacklist checks each path.
            if (mapping.HoldsSourcePath(version.Path)
                && (mapping.FilterMode != LibraryFilterMode.Blacklist
                    || !PathUtilities.IsItemFiltered(version.Path!, mapping.SourceRootFor(version.Path), mapping.FilterMode, mapping.FilteredItems)))
            {
                work.Add(new ContentRefreshWork(source, mapping, version));
            }
        }
    }

    /// <summary>
    /// A .strm on a peer is never a file to copy or link, whether it is one of the peer's links or one its
    /// users made: either way it points at someone else's file, so passing it on would be a second hop.
    /// </summary>
    /// <param name="item">The item as the source reports it.</param>
    /// <returns><c>true</c> when the item is a .strm file.</returns>
    internal static bool IsStrm(BaseItemDto item)
        => item.Path?.EndsWith(LinkPaths.Extension, StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Says whether a stored row was built by another enabled server for a different local file.
    /// </summary>
    private bool BelongsToAnotherServer(SyncItem row, string serverKey, string localPath)
    {
        if (string.IsNullOrEmpty(row.ServerKey)
            || string.Equals(row.ServerKey, serverKey, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrEmpty(row.LocalPath)
            || ConfigManager.Configuration.FindServer(row.ServerKey) is not { IsEnabled: true })
        {
            return false;
        }

        return !string.Equals(row.LocalPath, localPath, StringComparison.Ordinal)
            && !string.Equals(row.LocalPath, LinkPaths.LinkPathFor(localPath), StringComparison.Ordinal);
    }

    /// <summary>Records the server that built a row, so the sync task downloads from it.</summary>
    private static SyncItem? Stamp(SyncItem? item, ContentRefreshWork source)
    {
        if (item != null)
        {
            item.ServerKey = source.Source.Key;
        }

        return item;
    }

    /// <inheritdoc />
    protected override string ExtractKey(SyncItem record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return record.SourceItemId;
    }

    /// <summary>
    /// Two servers collide when they would land the same local file. The higher ranked server's
    /// offer wins, and a row from the other server for that file is retired and not treated as
    /// a removal, so a rank change never schedules a local file for deletion.
    /// </summary>
    /// <inheritdoc />
    protected override string? PriorityKeyOf(ContentRefreshWork source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var path = source.SourceItem.Path;
        return string.IsNullOrEmpty(path) ? null : LocalPathOf(source, path);
    }

    /// <summary>
    /// Settles two connections offering a file for the same place here by the mapping's version rule, not rank alone.
    /// The file this server holds stays unless an offer is strictly better and the held one may go.
    /// </summary>
    /// <inheritdoc />
    protected override Task<IReadOnlyDictionary<string, ContentRefreshWork>> ContestAsync(IReadOnlyDictionary<string, IReadOnlyList<ContentRefreshWork>> contested, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(contested);
        var now = DateTime.UtcNow;
        var playing = PlayingPaths();
        var winners = new Dictionary<string, ContentRefreshWork>(StringComparer.OrdinalIgnoreCase);
        foreach (var (localPath, offers) in contested)
        {
            var held = Table?.GetHoldingPath(localPath);
            var candidates = offers.Select((offer, rank) => Candidate(offer, rank, held, playing, now)).ToList();
            var keep = VersionChooser.Choose(offers[0].Mapping.VersionRule, candidates, 1, now);
            var winner = keep.Count == 0 ? null : offers.FirstOrDefault(o => CandidateId(o) == keep[0]);
            if (winner is not null)
            {
                winners[localPath] = winner;
            }
        }

        return Task.FromResult<IReadOnlyDictionary<string, ContentRefreshWork>>(winners);
    }

    private static string CandidateId(ContentRefreshWork offer) => offer.Source.Key + ":" + offer.SourceItem.Id?.ToString("N", CultureInfo.InvariantCulture);

    /// <summary>The paths of every file that plays here now, read once per contest.</summary>
    private HashSet<string> PlayingPaths()
        => (_sessions?.Sessions ?? Enumerable.Empty<MediaBrowser.Controller.Session.SessionInfo>())
            .Select(s => s.FullNowPlayingItem?.Path)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static VersionCandidate Candidate(ContentRefreshWork offer, int rank, SyncItem? held, IReadOnlySet<string>? playing, DateTime now)
    {
        var isHeld = held is not null
            && held.Status == SyncStatus.Synced
            && string.Equals(held.ServerKey, offer.Source.Key, StringComparison.OrdinalIgnoreCase)
            && string.Equals(held.SourceItemId, offer.SourceItem.Id?.ToString("N", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
        return new VersionCandidate(
            CandidateId(offer),
            MediaItemUtilities.GetItemSize(offer.SourceItem),
            MediaQualityReader.Read(offer.SourceItem),
            offer.SourceItem.DateCreated?.UtcDateTime ?? now,
            rank,
            isHeld,
            isHeld ? held!.LastSyncTime ?? held.StatusDate : null,
            isHeld && held!.LocalPath is { } path && playing?.Contains(path) == true);
    }

    /// <inheritdoc />
    protected override string? PriorityKeyOf(SyncItem record)
    {
        ArgumentNullException.ThrowIfNull(record);

        // A link is keyed by the file it stands in for.
        if (record.StorageMode.IsLink())
        {
            return LinkPaths.CopiedPathOf(record);
        }

        // So is a converted copy.
        if (record.IsConverted)
        {
            return LinkPaths.CopiedPathOf(record);
        }

        return string.IsNullOrEmpty(record.LocalPath) ? null : record.LocalPath;
    }

    /// <summary>
    /// A row is in scope when its <see cref="SyncItem.SourceLibraryId"/> is
    /// still mapped via an enabled <see cref="LibraryMapping"/>. Rows under a
    /// disabled mapping are inert, neither pruned nor scheduled for deletion.
    /// </summary>
    /// <inheritdoc />
    protected override bool IsInScope(SyncItem record)
    {
        ArgumentNullException.ThrowIfNull(record);

        // Two servers can share library ids, so scope follows the row's own server.
        if (string.IsNullOrEmpty(record.ServerKey))
        {
            return IsEnabledSourceLibrary(record.SourceLibraryId);
        }

        _scopeForRun ??= new HashSet<string>(
            ConfigManager.Configuration.GetPullServers().SelectMany(server => server.GetEnabledLibraryMappings().Select(mapping => MapKey(server.Key, mapping.SourceLibraryId))),
            StringComparer.OrdinalIgnoreCase);
        return _scopeForRun.Contains(MapKey(record.ServerKey, record.SourceLibraryId));
    }

    /// <summary>
    /// The enabled mappings by server and library, built on first use in a run and dropped when the
    /// next one starts.
    /// </summary>
    private HashSet<string>? _scopeForRun;

    /// <summary>
    /// <summary>
    /// Says whether the prune would act on a row, which leaves out rows that are Ignored, being deleted, or waiting for deletion approval.
    /// Leaving them out keeps real removals from adding up until the prune safety limit refuses every prune.
    /// </summary>
    /// <inheritdoc />
    protected override bool IsPruneCandidate(SyncItem record)
    {
        ArgumentNullException.ThrowIfNull(record);
        // With Removed files on Keep only a link is ever pruned.
        return !KeptAsItIs(record)
            && !_takenOver.ContainsKey(record.SourceItemId)
            && record.Status != SyncStatus.Ignored
            && record.Status != SyncStatus.Deleting
            && !(record.Status == SyncStatus.Pending && record.PendingType == PendingType.Deletion)
            && (record.StorageMode.IsLink() || ConfigManager.Configuration.MissingContentAction != MissingContentAction.Keep);
    }

    /// <summary>
    /// Says whether a link's file is offered by no server any more and its .strm is this plugin's own or already gone, so it is removed whatever Removed files says.
    /// A link the library filter leaves out, or a .strm someone else wrote, follows Removed files as a copy does.
    /// </summary>
    private bool IsGoneLink(SyncItem row, Dictionary<string, LibraryMapping> mappingById)
        => row.StorageMode.IsLink()
            && !ScopeChanged(row, mappingById)
            && (string.IsNullOrEmpty(row.LocalPath) || !File.Exists(row.LocalPath) || LinkFiles.IsOwnLink(row.LocalPath));

    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mkv", ".mp4", ".m4v", ".avi", ".mov", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".webm", ".iso", ".flv",
        ".mp3", ".flac", ".m4a", ".m4b", ".aac", ".ogg", ".opus", ".wav", ".wma", ".ape", ".epub", ".pdf"
    };

    /// <summary>Says whether a row is stale because the library filter changed and not because the source removed the item.</summary>
    private bool ScopeChanged(SyncItem row, Dictionary<string, LibraryMapping> mappingById)
        => IsBlacklistExcluded(row.ServerKey, row.SourceLibraryId, row.SourceItemId)
            || (MappingOf(row, mappingById) is { } mapping
                && ((mapping.FilterMode == LibraryFilterMode.Blacklist
                        && PathUtilities.IsItemFiltered(row.SourcePath, mapping.SourceRootFor(row.SourcePath), mapping.FilterMode, mapping.FilteredItems))
                    || (mapping.FilterMode == LibraryFilterMode.Whitelist && HasContainerEntry(mapping))));

    private static bool IsHiddenTitle(SyncItem row)
        => row.Status == SyncStatus.Ignored && ReasonText.Is(row.Reason, TranslationKeys.RowHidden);

    /// <summary>Builds a lookup from a row to its title's folder.</summary>
    private Func<SyncItem, string?> TitleFolders()
    {
        var mappings = MappingsByKey(ConfigManager.Configuration.Servers, enabledOnly: false);
        return row => !string.IsNullOrEmpty(row.LocalPath) && MappingOf(row, mappings) is { } mapping
            ? IgnoreFileWriter.TitleFolder(row.LocalPath, mapping.LocalRootPath)
            : null;
    }

    /// <summary>Removes the .ignore file of each hidden title the predicate picks and marks its rows Synced.</summary>
    private int ShowTitles(ContentSyncTableManager manager, IEnumerable<SyncItem> hidden, Func<SyncItem, string?> folderOf, Func<string, bool> show, string why)
    {
        var changed = 0;
        foreach (var title in hidden.GroupBy(row => folderOf(row) ?? string.Empty, StringComparer.OrdinalIgnoreCase))
        {
            if (!show(title.Key))
            {
                continue;
            }

            if (title.Key.Length > 0)
            {
                try
                {
                    IgnoreFileWriter.UnhideFolder(title.Key);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Logger.LogWarning(ex, "Could not remove the .ignore file in {Folder}", FormatUtilities.SanitizeForLog(title.Key));
                    continue;
                }
            }

            foreach (var row in title)
            {
                manager.UpdateStatus(row.SourceItemId, SyncStatus.Synced);
                changed++;
            }

            Logger.LogDebug("Showed {Folder} again, {Why}", title.Key.Length > 0 ? FormatUtilities.SanitizeForLog(title.Key) : "a title", why);
        }

        return changed;
    }

    private int ShowAllTitles(ContentSyncTableManager manager, IList<SyncItem> current)
    {
        var hidden = current.Where(IsHiddenTitle).ToList();
        return hidden.Count == 0 ? 0 : ShowTitles(manager, hidden, TitleFolders(), _ => true, "since Removed files is no longer Ignore");
    }

    /// <summary>
    /// Cancels the deletions that are waiting when Removed files is no longer Delete.
    /// The rows change in the list as well as the table, so a later step reading the list sees them.
    /// </summary>
    private int StandDownDeletions(ContentSyncTableManager manager, IList<SyncItem> current, HashSet<string> goneLinks)
    {
        var waiting = current
            .Where(row => !goneLinks.Contains(row.SourceItemId)
                && (row.Status == SyncStatus.Deleting || (row.Status == SyncStatus.Pending && row.PendingType == PendingType.Deletion)))
            .ToList();
        foreach (var row in waiting)
        {
            row.Status = SyncStatus.Synced;
            row.PendingType = null;
            row.StatusDate = DateTime.UtcNow;
        }

        var changed = manager.UpsertMany(waiting, (row, ex) => Logger.LogWarning(ex, "Could not cancel the waiting deletion of {Path}", FormatUtilities.SanitizeForLog(row.LocalPath ?? row.SourcePath)));

        if (changed > 0)
        {
            Logger.LogInformation("Cancelled {Count} deletion(s) that were waiting, since Removed files is no longer Delete", changed);
        }

        return changed;
    }

    /// <summary>
    /// Applies Removed files at once to one copy whose file left its source, the way the next scan would.
    /// Keep leaves it, Ignore hides its title once every file in the title is gone, and Delete marks it for deletion, at once or after approval.
    /// </summary>
    /// <param name="row">The copy's row.</param>
    /// <returns>What happened, as kept text for the hint's outcome.</returns>
    public string SettleGoneCopy(SyncItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var config = ConfigManager.Configuration;
        var manager = (ContentSyncTableManager)Manager;
        switch (config.MissingContentAction)
        {
            case MissingContentAction.Keep:
                return ReasonText.Of(TranslationKeys.SettleKept);
            case MissingContentAction.Ignore:
                var mappingById = MappingsByKey(config.GetPullServers(), enabledOnly: true);
                var hidden = HideGoneTitles(manager, manager.GetAllStrict(), new List<SyncItem> { row }, new HashSet<string>(StringComparer.OrdinalIgnoreCase), mappingById);
                return hidden > 0 ? ReasonText.Of(TranslationKeys.SettleHidden) : ReasonText.Of(TranslationKeys.SettleWaitsForTitle);
            default:
                var result = SyncStateService.ProcessMissingItem(manager, row, config.DeletionApproval, Logger);
                return row.Status switch
                {
                    SyncStatus.Deleting => ReasonText.Of(TranslationKeys.SettleDeleted),
                    SyncStatus.Pending => ReasonText.Of(TranslationKeys.SettleAwaitingApproval),
                    _ => result.Message ?? ReasonText.Of(TranslationKeys.SettleDone)
                };
        }
    }

    /// <summary>Hides each title folder whose every file is gone from the source with a .ignore file, and shows the titles that came back.</summary>
    private int HideGoneTitles(ContentSyncTableManager manager, IList<SyncItem> current, List<SyncItem> stale, HashSet<string> returned, Dictionary<string, LibraryMapping> mappingById)
    {
        var folderOf = TitleFolders();
        var gone = stale.Where(row => !ScopeChanged(row, mappingById)).ToList();
        var goneKeys = new HashSet<string>(gone.Select(row => row.SourceItemId), StringComparer.OrdinalIgnoreCase);
        var alive = new HashSet<string>(
            current.Where(row => !goneKeys.Contains(row.SourceItemId) && (!IsHiddenTitle(row) || returned.Contains(row.SourceItemId)))
                .Select(folderOf)
                .Where(folder => folder is not null)!,
            StringComparer.OrdinalIgnoreCase);
        var tracked = new HashSet<string>(current.Where(row => !string.IsNullOrEmpty(row.LocalPath)).Select(row => row.LocalPath!), StringComparer.OrdinalIgnoreCase);

        var changed = ShowTitles(manager, current.Where(IsHiddenTitle), folderOf, folder => folder.Length > 0 && alive.Contains(folder), "since some of it is back on the source");

        foreach (var title in gone.Where(row => folderOf(row) is not null).GroupBy(row => folderOf(row)!, StringComparer.OrdinalIgnoreCase))
        {
            if (alive.Contains(title.Key) || title.All(row => row.Status == SyncStatus.Ignored) || HasUntrackedMedia(title.Key, tracked))
            {
                continue;
            }

            try
            {
                if (!IgnoreFileWriter.HideFolder(title.Key))
                {
                    continue;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.LogWarning(ex, "Could not hide {Folder} with a .ignore file", FormatUtilities.SanitizeForLog(title.Key));
                continue;
            }

            Logger.LogDebug("Hid {Folder} with a .ignore file, since everything in it is gone from the source", FormatUtilities.SanitizeForLog(title.Key));
            foreach (var row in title.Where(row => row.Status != SyncStatus.Ignored))
            {
                if (SyncStateService.MarkHidden(manager, row, Logger).Changed)
                {
                    changed++;
                }
            }
        }

        return changed;
    }

    /// <summary>Says whether a folder holds media no row tracks, which is assumed when the folder cannot be read.</summary>
    private bool HasUntrackedMedia(string folder, HashSet<string> tracked)
    {
        try
        {
            return Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Any(file => MediaExtensions.Contains(Path.GetExtension(file)) && !tracked.Contains(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogDebug(ex, "Could not read {Folder}, so it is not hidden", FormatUtilities.SanitizeForLog(folder));
            return true;
        }
    }

    /// <inheritdoc />
    protected override bool PruneGuardApplies =>
        ConfigManager.Configuration.MissingContentAction != MissingContentAction.Keep
        || ConfigManager.Configuration.GetEnabledLibraryMappings().Any(m => m.StorageMode == StorageMode.Link);

    /// <summary>
    /// Leaves the status as it is, since <see cref="BuildRecordAsync"/> sets it from the approval settings. It is the last step before a row is stored, so a takeover settles here.
    /// </summary>
    /// <inheritdoc />
    protected override void DecideStatus(SyncItem record)
    {
        ArgumentNullException.ThrowIfNull(record);
        SettleTakeover(record);
    }

    /// <summary>Keeps a row whose converted copy moved to another offer this run, since it is that offer's row now.</summary>
    /// <inheritdoc />
    protected override bool CanRetire(SyncItem record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return base.CanRetire(record) && !_takenOver.ContainsKey(record.SourceItemId);
    }

    /// <inheritdoc />
    protected override Task<int> PruneStaleAsync(
        IReadOnlyDictionary<string, SyncItem> existing,
        HashSet<string> seenKeys,
        IProgress<double> progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(progress);

        var deleteMode = ConfigManager.Configuration.DeletionApproval;
        var action = ConfigManager.Configuration.MissingContentAction;
        var deletes = ConfigManager.Configuration.DeletesMissing;
        var hide = action == MissingContentAction.Ignore;
        var typedManager = (ContentSyncTableManager)Manager;

        var mappingById = MappingsByKey(ConfigManager.Configuration.GetPullServers(), enabledOnly: true);

        var stale = new List<SyncItem>();
        var fileless = new List<SyncItem>();
        var goneLinks = new List<SyncItem>();
        var blockedMappings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in existing)
        {
            if (seenKeys.Contains(kvp.Key) || !IsInScope(kvp.Value) || KeptAsItIs(kvp.Value) || _takenOver.ContainsKey(kvp.Key))
            {
                continue;
            }

            var goneLink = IsGoneLink(kvp.Value, mappingById);
            if (!goneLink && !deletes && !hide)
            {
                // A row with no file keeps nothing and would fail to download every run.
                var kept = kvp.Value;
                if (kept.StorageMode == StorageMode.Copy && kept.Status != SyncStatus.Ignored && SeenFor(kept) != 0
                    && (string.IsNullOrEmpty(kept.LocalPath) || !File.Exists(kept.LocalPath)))
                {
                    fileless.Add(kept);
                }

                continue;
            }

            // An empty answer cannot be told from a real removal, so the mapping is skipped.
            if (SeenFor(kvp.Value) == 0)
            {
                blockedMappings.Add(MapKey(kvp.Value.ServerKey, kvp.Value.SourceLibraryId));
                continue;
            }

            (goneLink ? goneLinks : stale).Add(kvp.Value);
        }

        if (blockedMappings.Count > 0)
        {
            Logger.LogWarning(
                "Refusing to prune rows under {Count} mapping(s) the source reported no items for, a stale library ID or transient empty answer is indistinguishable from real removal. If the library really is empty (or was re-created with a new ID), fix or reset the mapping from the dashboard",
                blockedMappings.Count);
            MarkPruneBlocked(ReasonText.Of(TranslationKeys.RunEmptyLibraries, blockedMappings.Count));
        }

        // The snapshot passed in predates this run's writes, so the table is read again.
        var goneLinkKeys = new HashSet<string>(goneLinks.Select(row => row.SourceItemId), StringComparer.OrdinalIgnoreCase);
        var current = typedManager.GetAllStrict();
        var settled = deletes ? 0 : StandDownDeletions(typedManager, current, goneLinkKeys);
        if (!hide)
        {
            settled += ShowAllTitles(typedManager, current);
        }

        settled += RemoveGoneLinks(typedManager, goneLinks, cancellationToken);
        foreach (var row in fileless)
        {
            typedManager.Delete(row.SourceItemId);
            settled++;
        }

        if (fileless.Count > 0)
        {
            Logger.LogDebug("{Task}: dropped {Count} row(s) for items the source no longer has and that hold no file here", Name, fileless.Count);
        }

        if (!deletes && !hide)
        {
            progress.Report(100);
            return Task.FromResult(settled);
        }

        if (hide)
        {
            progress.Report(100);
            var returned = new HashSet<string>(
                existing.Where(kvp => seenKeys.Contains(kvp.Key) && IsHiddenTitle(kvp.Value)).Select(kvp => kvp.Value.SourceItemId),
                StringComparer.OrdinalIgnoreCase);
            var remaining = current.Where(row => !goneLinkKeys.Contains(row.SourceItemId)).ToList();
            return Task.FromResult(settled + HideGoneTitles(typedManager, remaining, stale, returned, mappingById));
        }

        var pruned = 0;
        var reportEvery = Math.Max(1, stale.Count / 100);
        for (var i = 0; i < stale.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // A filter edit is a scope change, so its removals wait for approval.
                var effectiveMode = deleteMode == ApprovalMode.Enabled && ScopeChanged(stale[i], mappingById)
                    ? ApprovalMode.RequireApproval
                    : deleteMode;

                var result = SyncStateService.ProcessMissingItem(typedManager, stale[i], effectiveMode, Logger);
                if (result.Changed)
                {
                    pruned++;
                }
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Logger.LogWarning(ex, "Failed to process missing item {SourceItemId}", FormatUtilities.SanitizeForLog(stale[i].SourceItemId));
            }

            if ((i + 1) % reportEvery == 0)
            {
                progress.Report(100.0 * (i + 1) / stale.Count);
            }
        }

        progress.Report(100);
        return Task.FromResult(settled + pruned);
    }

    /// <summary>
    /// Schedules each gone link's .strm for removal, or drops the row when the .strm is already gone.
    /// </summary>
    private int RemoveGoneLinks(ContentSyncTableManager manager, List<SyncItem> goneLinks, CancellationToken cancellationToken)
    {
        var removed = 0;
        foreach (var link in goneLinks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (SyncStateService.ProcessMissingItem(manager, link, ApprovalMode.Enabled, Logger, ownLink: true).Changed)
                {
                    removed++;
                }
            }
            catch (Exception ex) when (ex is SqliteException or InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                Logger.LogWarning(ex, "Failed to process the gone link {SourceItemId}", FormatUtilities.SanitizeForLog(link.SourceItemId));
            }
        }

        if (removed > 0)
        {
            Logger.LogInformation("Removing {Count} link(s) whose file no server offers any more", removed);
        }

        return removed;
    }

    /// <inheritdoc />
    protected override Task FinalizeAsync(CancellationToken cancellationToken)
    {
        ResolveLocalItemIds(cancellationToken);
        return Task.CompletedTask;
    }

    /// <summary>
    /// The reason a row shows for a file deleted here by hand.
    /// </summary>
    public static readonly string HandDeletedReason = ReasonText.Of(TranslationKeys.RowHandDeleted);

    /// <summary>The reason a title waits because no path of its split has room. The next scan with room takes it.</summary>
    public static readonly string NoRoomReason = ReasonText.Of(TranslationKeys.RowNoRoom);

    /// <summary>
    /// Finds the mapping path a local file sits under, when that file or its title was deleted here by hand.
    /// </summary>
    private string? HandDeletedRoot(LibraryMapping mapping, string localPath)
    {
        if (_deletions is null)
        {
            return null;
        }

        foreach (var root in mapping.LocalRoots())
        {
            if (HandDeletionObserver.KeyOf(root, localPath) is { } key && HandDeletionStore.Contains(_deleted, root, key))
            {
                return root;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds an Ignored row for a file that waits, deleted here by hand or with no room on its split, so the table shows why it is not copied.
    /// </summary>
    private static SyncItem BuildWaiting(LibraryMapping mapping, BaseItemDto sourceItem, string sourceItemId, long sourceSize, DateTime sourceCreateDate, string localPath, SyncItem? existing, string reason)
    {
        var item = existing ?? new SyncItem
        {
            SourceLibraryId = mapping.SourceLibraryId,
            LocalLibraryId = mapping.LocalLibraryId,
            SourceItemId = sourceItemId
        };

        item.SourcePath = sourceItem.Path!;
        item.SourceSize = sourceSize;
        item.SourceCreateDate = sourceCreateDate;
        item.LocalPath = localPath;
        item.Status = SyncStatus.Ignored;
        item.PendingType = null;
        item.Reason = reason;
        item.StatusDate = existing?.Status == SyncStatus.Ignored ? existing.StatusDate : DateTime.UtcNow;
        return item;
    }

    /// <summary>
    /// Says whether a whitelist mapping holds a collection or playlist entry.
    /// A stale row under one can mean a membership edit and not a real removal, so its deletion waits for approval.
    /// </summary>
    private static bool HasContainerEntry(LibraryMapping mapping)
    {
        if (mapping.FilteredItems == null)
        {
            return false;
        }

        foreach (var fi in mapping.FilteredItems)
        {
            if (string.Equals(fi.Type, "BoxSet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(fi.Type, "Playlist", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Resolves <see cref="SyncItem.LocalItemId"/> for synced items that
    /// do not have one yet, by looking the path up in the local library.
    /// </summary>
    private void ResolveLocalItemIds(CancellationToken cancellationToken)
    {
        var typedManager = (ContentSyncTableManager)Manager;
        var syncedItems = typedManager.GetByStatus(SyncStatus.Synced);
        var resolved = 0;
        var batch = new List<SyncItem>(ResolveBatch);

        void Save()
        {
            resolved += typedManager.UpsertMany(batch, (row, ex) => Logger.LogDebug(ex, "Could not save the LocalItemId of {FileName}", FormatUtilities.SanitizeForLog(Path.GetFileName(row.LocalPath))));
            batch.Clear();
        }

        foreach (var item in syncedItems)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrEmpty(item.LocalItemId) || string.IsNullOrEmpty(item.LocalPath))
            {
                continue;
            }

            try
            {
                var localItem = _libraryManager.FindByPath(item.LocalPath, isFolder: false);
                if (localItem != null)
                {
                    item.LocalItemId = localItem.Id.ToString();
                    batch.Add(item);
                }
            }
            // One path the library cannot resolve must not stop the others.
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Failed to resolve LocalItemId for {FileName}", FormatUtilities.SanitizeForLog(Path.GetFileName(item.LocalPath)));
            }

            if (batch.Count >= ResolveBatch)
            {
                Save();
            }
        }

        Save();

        if (resolved > 0)
        {
            Logger.LogDebug("Resolved {Count} local item IDs", resolved);
        }
    }
}
