using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Siphonophore.Stolon;
using Jellyfin.Plugin.Zooid.Configuration;
using Jellyfin.Plugin.Zooid.Models.Common;
using Jellyfin.Plugin.Zooid.Models.Configuration;
using Jellyfin.Plugin.Zooid.Models.ContentSync;
using Jellyfin.Plugin.Zooid.Models.Queue;
using Jellyfin.Plugin.Zooid.Services.Clients;
using Jellyfin.Plugin.Zooid.Services.Configuration;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Cleanup;
using Jellyfin.Plugin.Zooid.Services.ContentSync.Tables;
using Jellyfin.Plugin.Zooid.Services.Database;
using Jellyfin.Plugin.Zooid.Tasks.Common;
using Jellyfin.Plugin.Zooid.Tasks.ContentSync;
using Jellyfin.Plugin.Zooid.Utilities;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.Zooid.Services.Queue;

/// <summary>
/// Applies a content hint through Sync content's own refresh and download, so the file arrives the way a scan would bring it.
/// A file a higher ranked server already tracks is left to that server.
/// </summary>
[PluginService(ServiceLifetime.Singleton)]
public sealed class ContentHintHandler
{
    private readonly IServiceProvider _services;
    private readonly IPluginConfigurationManager _configManager;
    private readonly ContentSyncTableManager _table;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<ContentHintHandler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ContentHintHandler"/> class.
    /// </summary>
    /// <param name="services">Builds the refresh and download tasks for one row.</param>
    /// <param name="configManager">Reads the Content settings and how the sources rank.</param>
    /// <param name="table">Tells which server already tracks a file.</param>
    /// <param name="libraryManager">Finds the new local item, for its title.</param>
    /// <param name="logger">Writes each file linked or downloaded.</param>
    public ContentHintHandler(IServiceProvider services, IPluginConfigurationManager configManager, ContentSyncTableManager table, ILibraryManager libraryManager, ILogger<ContentHintHandler> logger)
    {
        _services = services;
        _configManager = configManager;
        _table = table;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    /// <summary>Applies one content hint.</summary>
    /// <param name="hint">The hint that names the file on the origin.</param>
    /// <param name="origin">The server entry of the origin, whose library mappings apply.</param>
    /// <param name="client">Reads the item from the origin.</param>
    /// <param name="cancellationToken">Cancels the read and the download.</param>
    /// <returns>How the hint ended.</returns>
    public async Task<HintApplyResult> ApplyAsync(InboundHint hint, SourceServer origin, SourceServerClient client, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(hint);
        ArgumentNullException.ThrowIfNull(origin);
        ArgumentNullException.ThrowIfNull(client);

        var config = _configManager.Configuration;
        if (!config.EnableContentSync)
        {
            return HintApplyResult.Dropped(HintCode.ModuleOff, ReasonText.Of(TranslationKeys.HintContentSyncOff));
        }

        if (!Guid.TryParse(hint.Key, out var originItemId))
        {
            return HintApplyResult.Dropped(HintCode.Invalid, ReasonText.Of(TranslationKeys.HintKeyNotItemId));
        }

        var mapping = HintMapping.FindBySourcePath(origin, hint.ItemPath);
        if (mapping is null)
        {
            return HintApplyResult.Dropped(HintCode.NotMapped, ReasonText.Of(TranslationKeys.HintPathNotMappedFrom, hint.ItemPath, origin.DisplayName));
        }

        var dto = await client.FindItemDetailsAsync(originItemId, cancellationToken).ConfigureAwait(false);

        // A list by ids leaves out a film's other versions, which the film's own hint brings.
        if (dto is null && await client.HoldsItemAsync(originItemId, cancellationToken).ConfigureAwait(false))
        {
            return HintApplyResult.Kept(HintCode.Unchanged, ReasonText.Of(TranslationKeys.HintOtherVersion, origin.DisplayName));
        }

        // An answer with no item means the file is gone. A failed read throws.
        if (dto is null || !dto.Id.HasValue)
        {
            var held = _table.GetByKey(originItemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture));
            var removedPaths = new List<string>();

            // A link holds nothing, so it is settled without the scan's safety limits.
            if (held is { StorageMode: StorageMode.Link }
                && string.Equals(held.ServerKey, origin.Key, StringComparison.OrdinalIgnoreCase)
                && held.Status is not (SyncStatus.Ignored or SyncStatus.Deleting)
                && (string.IsNullOrEmpty(held.LocalPath) || !System.IO.File.Exists(held.LocalPath) || Links.LinkFiles.IsOwnLink(held.LocalPath))
                && _services.GetService<Links.LinkRehomer>() is { } rehomer)
            {
                var movedTo = await rehomer.SettleGoneAsync(held, cancellationToken).ConfigureAwait(false);
                if (movedTo is not null)
                {
                    RefreshFolders(new[] { held.LocalPath });
                    return HintApplyResult.Dropped(HintCode.SourceGone, ReasonText.Of(TranslationKeys.HintFileLeftLinkMoved, origin.DisplayName, movedTo));
                }

                FileDeletionService.ProcessPendingDeletions(_table, config, _logger, removedPaths, _services.GetService<RemovedItemsStore>(), cancellationToken);
                RefreshFolders(removedPaths);
                return HintApplyResult.Dropped(HintCode.SourceGone, ReasonText.Of(TranslationKeys.HintFileLeftLinkRemoved, origin.DisplayName));
            }

            // A copy follows Removed files as soon as its source says the file left, without waiting for a scan.
            if (HintProtocol.IsContentRemoval(hint.ItemType)
                && held is { StorageMode: StorageMode.Copy }
                && string.Equals(held.ServerKey, origin.Key, StringComparison.OrdinalIgnoreCase)
                && held.Status is not (SyncStatus.Ignored or SyncStatus.Deleting))
            {
                var outcome = ActivatorUtilities.CreateInstance<UpdateSyncTablesTask>(_services).SettleGoneCopy(held);
                if (held.Status == SyncStatus.Deleting)
                {
                    FileDeletionService.ProcessPendingDeletions(_table, config, _logger, removedPaths, _services.GetService<RemovedItemsStore>(), cancellationToken);
                }

                RefreshFolders(removedPaths.Append(held.LocalPath));
                return HintApplyResult.Dropped(HintCode.SourceGone, ReasonText.Of(TranslationKeys.HintFileLeftOutcome, origin.DisplayName, outcome));
            }

            return HintApplyResult.Dropped(HintCode.SourceGone, HintProtocol.IsContentRemoval(hint.ItemType)
                ? ReasonText.Of(TranslationKeys.HintFileLeftUntracked, origin.DisplayName)
                : ReasonText.Of(TranslationKeys.HintItemGoneFrom, origin.DisplayName));
        }

        if (string.IsNullOrEmpty(dto.Path))
        {
            return HintApplyResult.Dropped(HintCode.Unreadable, ReasonText.Of(TranslationKeys.HintNoFilePath, origin.DisplayName));
        }

        mapping = HintMapping.FindBySourcePath(origin, dto.Path);
        if (mapping is null)
        {
            return HintApplyResult.Dropped(HintCode.NotMapped, ReasonText.Of(TranslationKeys.HintItemPathNotMapped, origin.DisplayName, dto.Path));
        }

        // A filtered file that arrived by hint would be removed by the next scan.
        if (PathUtilities.IsItemFiltered(dto.Path, mapping.SourceRootFor(dto.Path), mapping.FilterMode, mapping.FilteredItems))
        {
            return HintApplyResult.Dropped(HintCode.Filtered, mapping.FilterMode == LibraryFilterMode.Whitelist
                ? ReasonText.Of(TranslationKeys.HintNotOnAllowList)
                : ReasonText.Of(TranslationKeys.HintOnBlockList));
        }

        // A .strm points at a file the origin does not hold.
        if (UpdateSyncTablesTask.IsStrm(dto))
        {
            return HintApplyResult.Dropped(HintCode.Filtered, ReasonText.Of(TranslationKeys.HintStrm));
        }

        var localPath = LocalPathOf(origin, mapping, dto);
        var scanServers = config.GetPullServers();
        var originIndex = scanServers.FindIndex(s => string.Equals(s.Key, origin.Key, StringComparison.OrdinalIgnoreCase));
        if (HigherPriorityServer(scanServers, originIndex, origin, localPath) is { } owner)
        {
            return HintApplyResult.Dropped(HintCode.Priority, ReasonText.Of(TranslationKeys.HintPriority, owner));
        }

        var copy = await client.CopyAtAsync(dto.Path, cancellationToken).ConfigureAwait(false);
        var localServerId = _services.GetService<Connections.IdentityStore>()?.ServerId();

        // A file the announcing server was itself given is left to its origin.
        if (Links.AlwaysKeep.StorageFor(mapping, dto.Path) != StorageMode.Link
            && UpdateSyncTablesTask.DecidedElsewhere(config, localServerId, origin.Key, copy?.OriginServerId, localPath) is { } decider)
        {
            return HintApplyResult.Dropped(HintCode.Priority, ReasonText.Of(TranslationKeys.HintDecidedElsewhere, decider));
        }

        var source = new ScanSource(origin, client, Math.Max(0, originIndex));
        var refresh = ActivatorUtilities.CreateInstance<UpdateSyncTablesTask>(_services);

        // A converted copy of a title this server has in another form is not a second file to take.
        if (copy?.Converted == true && refresh.HoldsConvertedTitle(new ContentRefreshWork(source, mapping, dto), copy))
        {
            return HintApplyResult.Dropped(HintCode.Priority, ReasonText.Of(TranslationKeys.HintConvertedTitleHere));
        }

        // A new id may be an old file renamed or given a new container, so its row follows the file instead of a second copy arriving.
        var key = originItemId.ToString("N", System.Globalization.CultureInfo.InvariantCulture);
        var tracked = _table.GetByKey(key);
        var existing = tracked ?? await PairWithReplacedRowAsync(origin, client, mapping, dto, key, cancellationToken).ConfigureAwait(false);
        var pathBefore = existing?.LocalPath;

        // The origin announced a change to a file it kept under the same id, which may keep its size, so the cached copy is an older version.
        if (tracked is not null && StorageModes.IsLink(tracked.StorageMode))
        {
            _services.GetService<Links.LinkCache>()?.Invalidate(key);
        }

        var record = await refresh.RefreshOneAsync(new ContentRefreshWork(source, mapping, dto), cancellationToken).ConfigureAwait(false);

        // A link follows every change on its source, so its .strm and .nfo are written again.
        if (existing is not null && record is { Status: SyncStatus.Synced } && StorageModes.IsLink(record.StorageMode))
        {
            record.Status = SyncStatus.Queued;
            record.StatusDate = DateTime.UtcNow;
            _table.Upsert(record);
        }

        // A followed rename moved the file without a download, so both folders are refreshed here.
        if (record is not null && pathBefore is not null && !string.Equals(pathBefore, record.LocalPath, StringComparison.Ordinal))
        {
            RefreshFolders(new[] { pathBefore, record.LocalPath });
        }

        // When the hinted item is passed over, its other versions are passed over too.
        if (record is null)
        {
            return refresh.LinkingRefusedBy(origin.Key)
                ? HintApplyResult.Dropped(HintCode.Filtered, ReasonText.Of(TranslationKeys.HintNoLinksOffered, origin.DisplayName))
                : HintApplyResult.Dropped(HintCode.Filtered, ReasonText.Of(TranslationKeys.HintFilteredOrNoPath));
        }

        var others = new List<ContentRefreshWork>();
        UpdateSyncTablesTask.AddOtherVersions(others, source, mapping, dto);
        var records = new List<SyncItem?> { record };
        foreach (var item in others)
        {
            // A version a higher ranked server provides is left to it.
            if (HigherPriorityServer(scanServers, originIndex, origin, LocalPathOf(origin, mapping, item.SourceItem)) is null)
            {
                records.Add(await refresh.RefreshOneAsync(item, cancellationToken).ConfigureAwait(false));
            }
        }

        string? failure = null;
        string? waiting = null;
        var applied = 0;
        foreach (var row in records.Where(r => r is not null && r.Status == SyncStatus.Queued))
        {
            var download = ActivatorUtilities.CreateInstance<SyncMissingContentTask>(_services);
            if (await download.ApplyRowAsync(row!, source, cancellationToken).ConfigureAwait(false))
            {
                applied++;
                _logger.LogDebug(
                    "{Action} {Path} on a hint from '{Origin}'",
                    StorageModes.IsLink(row!.StorageMode) ? "Linked" : "Downloaded",
                    FormatUtilities.SanitizeForLog(row.LocalPath),
                    FormatUtilities.SanitizeForLog(origin.DisplayName));
            }
            else if (row!.Status == SyncStatus.Queued)
            {
                // The source is still converting the file, which is collected once it is ready.
                waiting = row.Reason;
            }
            else
            {
                failure ??= row!.Reason ?? (StorageModes.IsLink(row.StorageMode) ? ReasonText.Of(TranslationKeys.HintLinkNotWritten) : ReasonText.Of(TranslationKeys.HintDownloadFailed));
            }
        }

        // Versions apply one by one, so a retry applies only the ones that failed.
        if (failure is not null)
        {
            return HintApplyResult.RetryLater(failure);
        }

        if (applied == 0 && waiting is not null)
        {
            return HintApplyResult.Kept(HintCode.Unchanged, waiting);
        }

        if (applied == 0)
        {
            return record.Status switch
            {
                SyncStatus.Pending => HintApplyResult.Kept(HintCode.AwaitingApproval, ReasonText.Of(TranslationKeys.HintAwaitingApproval)),
                SyncStatus.Ignored => HintApplyResult.Dropped(HintCode.Ignored, ReasonText.Of(TranslationKeys.HintRowIgnored)),
                _ => HintApplyResult.Unchanged
            };
        }

        return HintApplyResult.Applied;
    }

    /// <summary>
    /// Finds the row of the file a new source file replaced, and moves it to the new file's id. It is the one row from the same server and library mapping whose file sat in the same source folder, is gone from the source, and had the same size or is the same episode or film.
    /// With no such row, or more than one, nothing moves and the file arrives as a new one.
    /// </summary>
    /// <returns>The moved row, or null.</returns>
    private async Task<SyncItem?> PairWithReplacedRowAsync(SourceServer origin, SourceServerClient client, LibraryMapping mapping, Jellyfin.Sdk.Generated.Models.BaseItemDto dto, string key, CancellationToken cancellationToken)
    {
        var folder = System.IO.Path.GetDirectoryName(dto.Path);
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }

        var size = MediaItemUtilities.GetItemSize(dto);
        var fitting = new List<SyncItem>();
        foreach (var row in _table.GetInSourceFolder(origin.Key, mapping.SourceLibraryId, folder))
        {
            if (string.Equals(row.SourceItemId, key, StringComparison.OrdinalIgnoreCase)
                || row.Status == SyncStatus.Ignored
                || !RenameMatcher.Fits(dto, size, row, LocalItemOf(row))
                || !Guid.TryParse(row.SourceItemId, out var oldId))
            {
                continue;
            }

            // A file still on the source, as an item or another version of a film, is a sibling, not the one replaced.
            if (await client.FindItemDetailsAsync(oldId, cancellationToken).ConfigureAwait(false) is null
                && !await client.HoldsItemAsync(oldId, cancellationToken).ConfigureAwait(false))
            {
                fitting.Add(row);
            }
        }

        if (RenameMatcher.Single(fitting) is not { } replaced)
        {
            if (fitting.Count > 1)
            {
                _logger.LogDebug("{Path} on '{Origin}' could be any of {Count} files that left its folder, so it arrives as a new file", FormatUtilities.SanitizeForLog(dto.Path), FormatUtilities.SanitizeForLog(origin.DisplayName), fitting.Count);
            }

            return null;
        }

        if (!_table.Rekey(replaced.SourceItemId, key))
        {
            return null;
        }

        FollowInLinkCache(replaced, key, size);
        _logger.LogDebug("{Old} became {New} on '{Origin}', so the row here follows it", FormatUtilities.SanitizeForLog(System.IO.Path.GetFileName(replaced.SourcePath)), FormatUtilities.SanitizeForLog(System.IO.Path.GetFileName(dto.Path)), FormatUtilities.SanitizeForLog(origin.DisplayName));
        return _table.GetByKey(key);
    }

    /// <summary>Finds this server's item for a row, by its id or else its path, or null.</summary>
    private MediaBrowser.Controller.Entities.BaseItem? LocalItemOf(SyncItem row)
        => (Guid.TryParse(row.LocalItemId, out var id) ? _libraryManager.GetItemById(id) : null)
            ?? (string.IsNullOrEmpty(row.LocalPath) ? null : _libraryManager.FindByPath(row.LocalPath, false));

    /// <summary>Carries a cached link over to the new id when the bytes are the same, and drops it when they changed.</summary>
    private void FollowInLinkCache(SyncItem replaced, string newKey, long newSize)
    {
        if (!StorageModes.IsLink(replaced.StorageMode) || _services.GetService<Links.LinkCache>() is not { } cache || cache.PathFor(replaced.SourceItemId) is not { } cached)
        {
            return;
        }

        if (newSize <= 0 || replaced.SourceSize != newSize || !cache.Adopt(newKey, cached, newSize))
        {
            cache.Remove(replaced.SourceItemId);
        }
    }

    /// <summary>
    /// Asks Jellyfin to refresh only the folders that hold files this handler changed, and to scan the library when that is not possible.
    /// </summary>
    private void RefreshFolders(IEnumerable<string?> changedFiles)
    {
        var files = changedFiles.Where(f => !string.IsNullOrEmpty(f)).Select(f => f!).ToList();
        if (files.Count == 0)
        {
            return;
        }

        var monitor = _services.GetService<ILibraryMonitor>();
        if (monitor is null
            || !ChangedFolders.Report(files, monitor.ReportFileSystemChanged, path => _libraryManager.FindByPath(path, true) is MediaBrowser.Controller.Entities.Folder and not MediaBrowser.Controller.Entities.AggregateFolder and not MediaBrowser.Controller.Entities.UserRootFolder and not MediaBrowser.Controller.Entities.CollectionFolder, _logger))
        {
            _libraryManager.QueueLibraryScan();
        }
    }

    /// <summary>Names the first server ranked above the origin that already provides the file at this path, or null when none does.</summary>
    private string? HigherPriorityServer(List<SourceServer> scanServers, int originIndex, SourceServer origin, string localPath)
    {
        var tracked = _table.GetHoldingPath(localPath)
            ?? (Links.LinkPaths.LinkPathFor(localPath) is { } linkPath && _table.GetByLocalPath(linkPath) is { } link && StorageModes.IsLink(link.StorageMode) ? link : null);
        // A converted copy that was passed on gives way to any original.
        if (tracked is null || tracked is { IsConverted: true, ConvertedForHere: false } || string.Equals(tracked.ServerKey, origin.Key, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var trackedIndex = scanServers.FindIndex(s => string.Equals(s.Key, tracked.ServerKey, StringComparison.OrdinalIgnoreCase));
        return trackedIndex >= 0 && trackedIndex < originIndex ? scanServers[trackedIndex].DisplayName : null;
    }

    /// <summary>
    /// Where a file would land here: the split path that holds or would take its title folder, or the one local root.
    /// </summary>
    private string LocalPathOf(SourceServer origin, LibraryMapping mapping, Jellyfin.Sdk.Generated.Models.BaseItemDto dto)
        => _services.GetService<ContentSync.MappingPaths>()?.LocalPathFor(origin, mapping, dto.Path!, MediaItemUtilities.GetItemSize(dto))
            ?? PathUtilities.TranslatePath(dto.Path!, mapping.SourceRootFor(dto.Path!), mapping.LocalRootPath);
}
