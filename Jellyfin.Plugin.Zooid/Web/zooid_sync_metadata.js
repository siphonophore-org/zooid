// zooid_sync_metadata.js
// The Metadata sync table and its detail modal. Built by zooid_sync_page.js from the page context
// and the table kit in zooid_sync_table.js.

// createMetadataSyncTableModule
// Builds the Metadata tool: its table, status counts, health figures, and detail modal.
//
// Inputs
// ctx [object]: The page context from zooid_sync_page.js.
// kit [object]: The table kit from createSyncTableKit.
//
// Output
// [object]: The view's module, with table, currentConfig, init, loadAll, loadStatus, loadItems, and the
// modal and bulk actions.
// formatSegmentTime
// Writes a time in ticks as minutes and seconds, with hours when it has any.
//
// Inputs
// ticks [number]: The time, in ticks of 100 nanoseconds.
//
// Output
// [string]: The time, such as 1:05 or 1:02:05.
function formatSegmentTime(ticks) {
    var total = Math.max(0, Math.floor((Number(ticks) || 0) / 10000000));
    var hours = Math.floor(total / 3600);
    var minutes = Math.floor((total % 3600) / 60);
    var seconds = total % 60;
    var pad = function(n) { return n < 10 ? '0' + n : String(n); };
    return hours > 0 ? hours + ':' + pad(minutes) + ':' + pad(seconds) : minutes + ':' + pad(seconds);
}

export function createMetadataSyncTableModule(ctx, kit) {
    'use strict';

    var view = ctx.view;
    var ZooidShared = ctx.shared;
    var createSyncTableModule = kit.createSyncTableModule;
    var renderRowInfo = kit.renderRowInfo;
    var renderChangeBadges = kit.renderChangeBadges;
    var setHealthLastSync = kit.setHealthLastSync;
    var setHealthCount = kit.setHealthCount;
    var parseJsonSafe = kit.parseJsonSafe;
    var formatImageDisplay = kit.formatImageDisplay;
    var showObjectVersion = kit.showObjectVersion;
    var t = ZooidShared.t;

    var MetadataSyncTableModule = createSyncTableModule({
        name: 'Metadata',
        prefix: 'metadata',
        containerId: 'metadataSyncItemsTableContainer',
        listEndpoint: 'MetadataItems',
        statusEndpoint: 'MetadataStatus',
        itemsEndpoint: 'MetadataItems',
        retryEndpoint: 'MetadataItems/Queue',
        modalId: 'metadataSyncItemDetailModal',
        modalButtonPrefix: 'btnMetadataSyncModal',
        tasks: {
            refresh: { key: 'ZooidRefreshMetadataTable' },
            sync: { key: 'ZooidMissingMetadata' }
        },
        messages: {
            startRefreshFailed: 'ErrorStartMetadataRefresh',
            startSyncFailed: 'ErrorStartMetadataSync',
            ignoredOne: 'ToastItemsIgnoredOne',
            ignoredMany: 'ToastItemsIgnoredMany',
            queuedOne: 'ToastItemsQueuedOne',
            queuedMany: 'ToastItemsQueuedMany',
            ignoreFailed: 'ErrorIgnoreItems',
            queueFailed: 'ErrorQueueItems',
            retryNone: 'ToastNoErroredMetadata',
            retriedOne: 'ToastErroredMetadataRetriedOne',
            retriedMany: 'ToastErroredMetadataRetriedMany',
            retriedUnknown: 'ToastErroredMetadataRetried',
            retryFailed: 'ErrorRetryMetadata',
            statusUpdated: 'ToastItemStatusUpdated',
            statusFailed: 'ErrorItemStatusUpdate'
        },
        search: true,
        emptyMessage: t.tr('EmptyMetadataItems'),
        columns: function(self) {
            return [
                {
                    key: 'item',
                    label: t.tr('ColumnItem'),
                    type: 'custom',
                    className: 'stolon-table-cell-with-thumb',
                    image: function(item) { return ZooidShared.proxyImage(item.SourceItemId, false, item.ServerKey); },
                    imageShape: function(item) { return ZooidShared.thumbShape(item.ItemType); },
                    render: function(item) {
                        var libraries = (item.SourceLibraryName || t.tr('Unknown')) + ' → ' + (item.LocalLibraryName || t.tr('Unknown'));
                        return renderRowInfo(item.ItemName || t.tr('Unknown'), libraries, item, item.Status);
                    }
                },
                {
                    key: 'changes',
                    label: t.tr('ColumnChanges'),
                    type: 'custom',
                    className: 'zooid-details-cell',
                    render: function(item) {
                        // Only categories enabled in the config count.
                        var config = self.currentConfig || {};
                        var changes = [];
                        if (config.MetadataSyncMetadata !== false && item.HasMetadataChanges) changes.push(t.tr('LabelMetadata'));
                        if (config.MetadataSyncImages !== false && item.HasImagesChanges) changes.push(t.tr('Images'));
                        if (config.MetadataSyncPeople === true && item.HasPeopleChanges) changes.push(t.tr('People'));
                        if (config.MetadataSyncStudios !== false && item.HasStudiosChanges) changes.push(t.tr('Studios'));
                        if (config.MetadataSyncSegmentProvider === true && item.HasSegmentsChanges) changes.push(t.tr('ChangeSegments'));
                        return renderChangeBadges(changes);
                    }
                },
                { key: 'Status', label: t.tr('HeaderStatus'), type: 'status' }
            ];
        },
        loadHealth: function() {
            return ZooidShared.getConfig().then(function(config) {
                setHealthLastSync('metadataHealthLastSync', config.LastMetadataSyncTime);
                setHealthCount('metadataHealthLibraryCount', ZooidShared.allLibraryMappings(config).length);
            });
        },
        statusRequest: function(item, status) {
            return { endpoint: 'MetadataItems/' + (status === 'Ignored' ? 'Ignore' : 'Queue'), body: { Ids: [item.Id] } };
        },
        methods: {
            showDetail: function(item) {
                this.showItemDetail(item.Id);
            },

            showItemDetail: function(itemId) {
                var self = this;
                // Only the newest click may fill the modal. A slower reply for an earlier row, or one that
                // lands after the modal was closed, is dropped instead of showing the wrong item.
                var seq = ++self._detailSeq;

                ZooidShared.apiRequest('MetadataItems/' + itemId).then(function(item) {
                    if (seq !== self._detailSeq) return;
                    if (!item) {
                        ZooidShared.syncStatus(t.tr('ErrorItemNotFound'), true);
                        return;
                    }

                    self.currentModalItem = item;

                    view.querySelector('#metadataSyncModalTitle').textContent = item.ItemName || t.tr('Unknown');

                    var statusBadge = view.querySelector('#metadataSyncModalStatusBadge');
                    statusBadge.textContent = item.Status ? kit.statusName(item.Status) : t.tr('Unknown');
                    statusBadge.className = 'stolon-table-status-badge ' + item.Status;

                    var sourceServerName = ZooidShared.serverNameFor(self.currentConfig, item.ServerKey);
                    var localServerName = ZooidShared.localServerName || t.tr('ServerLocal');
                    view.querySelector('#metadataSyncModalServerMapping').textContent = sourceServerName + ' \u2192 ' + localServerName;

                    if (item.LastSyncTime) {
                        view.querySelector('#metadataSyncModalLastSync').textContent =
                            ZooidShared.formatRelativeTime(new Date(item.LastSyncTime));
                    } else {
                        view.querySelector('#metadataSyncModalLastSync').textContent = '-';
                    }
                    showObjectVersion('metadataSyncModalVersion', { kind: 'Metadata', localItemId: item.LocalItemId });

                    var sourceLib = item.SourceLibraryName || t.tr('Unknown');
                    var localLib = item.LocalLibraryName || t.tr('Unknown');
                    view.querySelector('#metadataSyncModalLibrary').textContent = sourceLib + ' \u2192 ' + localLib;

                    var errorSection = view.querySelector('#metadataSyncModalErrorSection');
                    if (item.Status === 'Errored' && item.ErrorMessage) {
                        view.querySelector('#metadataSyncModalError').textContent = item.ErrorMessage;
                        errorSection.classList.remove('stolon-hidden');
                    } else {
                        errorSection.classList.add('stolon-hidden');
                    }

                    self.buildChangesSummary(item);

                    view.querySelector('#metadataSyncModalSourcePath').textContent = item.SourcePath || '-';
                    view.querySelector('#metadataSyncModalLocalPath').textContent = item.LocalPath || '-';

                    kit.drawCompare(view.querySelector('#metadataSyncModalCompare'), self.compareEntries(item), sourceServerName, localServerName);

                    self._sidecar.open();
                }).catch(function(err) {
                    if (seq !== self._detailSeq) return;
                    console.error('Failed to load metadata item details:', err);
                    ZooidShared.syncStatus(t.tr('ErrorItemDetailsLoad'), true);
                });
            },

            buildChangesSummary: function(item) {
                var container = view.querySelector('#metadataSyncModalChangesSummary');
                var config = this.currentConfig || {};
                var html = '';
                var badge = function(label, changed) {
                    html += ZooidShared.badge(changed ? 'orange' : 'green', t.format(changed ? 'BadgeCategoryChanges' : 'BadgeCategorySynced', label));
                };

                var sourceMetadata = parseJsonSafe(item.SourceMetadataValue) || {};
                var localMetadata = parseJsonSafe(item.LocalMetadataValue) || {};
                var differs = function(source, local) {
                    return JSON.stringify((source || []).slice().sort()) !== JSON.stringify((local || []).slice().sort());
                };

                if (config.MetadataSyncMetadata !== false) badge(t.tr('LabelMetadata'), item.HasMetadataChanges === true);
                if (config.MetadataSyncGenres !== false) badge(t.tr('Genres'), differs(sourceMetadata.Genres, localMetadata.Genres));
                if (config.MetadataSyncTags !== false) badge(t.tr('Tags'), differs(sourceMetadata.Tags, localMetadata.Tags));
                if (config.MetadataSyncImages !== false) badge(t.tr('Images'), item.HasImagesChanges === true);
                if (config.MetadataSyncPeople === true) badge(t.tr('People'), item.HasPeopleChanges === true);
                if (config.MetadataSyncStudios !== false) badge(t.tr('Studios'), item.HasStudiosChanges === true);
                if (config.MetadataSyncSegmentProvider === true) badge(t.tr('ChangeSegments'), item.HasSegmentsChanges === true);

                container.innerHTML = html;
            },

            // compareEntries
            // The rows of the comparison: a section for each category that syncs, each with its rows, and a note on
            // why a category has changes when the rows alone do not show it.
            //
            // Inputs
            // item [object]: The row's details.
            //
            // Output
            // [object[]]: The entries, as drawCompare takes them.
            compareEntries: function(item) {
                var self = this;
                var config = this.currentConfig || {};
                var entries = [];
                var sourceMetadata = parseJsonSafe(item.SourceMetadataValue) || {};
                var localMetadata = parseJsonSafe(item.LocalMetadataValue) || {};
                var note = function(text) { if (text) entries.push({ note: t.format('NoteChanged', text) }); };

                if (config.MetadataSyncMetadata !== false) {
                    entries.push({ section: t.tr('LabelMetadata') });
                    entries = entries.concat(self.coreRows(sourceMetadata, localMetadata));
                    if (item.HasMetadataChanges) note(item.MetadataChangesDetail);
                }
                if (config.MetadataSyncGenres !== false) {
                    entries.push({ section: t.tr('Genres') });
                    entries = entries.concat(self.listRows('genres', sourceMetadata.Genres, localMetadata.Genres));
                }
                if (config.MetadataSyncTags !== false) {
                    entries.push({ section: t.tr('Tags') });
                    entries = entries.concat(self.listRows('tags', sourceMetadata.Tags, localMetadata.Tags));
                }
                if (config.MetadataSyncStudios !== false) {
                    entries.push({ section: t.tr('Studios') });
                    entries = entries.concat(self.listRows('studios', parseJsonSafe(item.SourceStudiosValue), parseJsonSafe(item.LocalStudiosValue)));
                }
                if (config.MetadataSyncPeople === true) {
                    var names = function(list) { return (Array.isArray(list) ? list : []).filter(function(p) { return p && p.Name; }).map(function(p) { return p.Name; }); };
                    entries.push({ section: t.tr('People') });
                    entries = entries.concat(self.listRows('people', names(parseJsonSafe(item.SourcePeopleValue)), names(parseJsonSafe(item.LocalPeopleValue))));
                }
                if (config.MetadataSyncImages !== false) {
                    entries.push({ section: t.tr('Images') });
                    entries = entries.concat(self.imageRows(parseJsonSafe(item.SourceImagesValue), parseJsonSafe(item.LocalImagesValue)));
                    if (item.HasImagesChanges) note(item.ImagesChangesDetail);
                }
                if (config.MetadataSyncSegmentProvider === true) {
                    entries.push({ section: t.tr('HeaderMediaSegments') });
                    entries = entries.concat(self.segmentRows(parseJsonSafe(item.SourceSegmentsValue), parseJsonSafe(item.LocalSegmentsValue)));
                }
                return entries;
            },

            // coreRows
            // The rows of an item's own fields and its provider IDs.
            coreRows: function(source, local) {
                var self = this;
                var fields = [
                    { key: 'Name', label: t.tr('Name') },
                    { key: 'OriginalTitle', label: t.tr('LabelOriginalTitle') },
                    { key: 'ForcedSortName', label: t.tr('FieldForcedSortName') },
                    { key: 'Overview', label: t.tr('Overview') },
                    { key: 'Tagline', label: t.tr('LabelTagline') },
                    { key: 'OfficialRating', label: t.tr('OptionParentalRating') },
                    { key: 'CustomRating', label: t.tr('LabelCustomRating') },
                    { key: 'CommunityRating', label: t.tr('OptionCommunityRating') },
                    { key: 'CriticRating', label: t.tr('FieldCriticRating') },
                    { key: 'PremiereDate', label: t.tr('OptionReleaseDate'), isDate: true },
                    { key: 'EndDate', label: t.tr('LabelEndDate'), isDate: true },
                    { key: 'ProductionYear', label: t.tr('LabelYear') },
                    { key: 'AspectRatio', label: t.tr('AspectRatio') },
                    { key: 'Video3DFormat', label: t.tr('Label3DFormat') },
                    { key: 'IndexNumber', label: t.tr('IndexNumber') },
                    { key: 'ParentIndexNumber', label: t.tr('FieldParentIndexNumber') },
                    { key: 'PreferredMetadataCountryCode', label: t.tr('LabelCountry') },
                    { key: 'PreferredMetadataLanguage', label: t.tr('FieldPreferredLanguage') },
                    { key: 'LockData', label: t.tr('FieldLockItem'), isBoolean: true },
                    { key: 'LockedFields', label: t.tr('FieldLockedFields'), isArray: true }
                ];
                var rows = fields.map(function(field) {
                    return kit.compareRow('field-' + field.key, field.label, self.valueText(source[field.key], field), self.valueText(local[field.key], field));
                });
                var sourceIds = source.ProviderIds || {};
                var localIds = local.ProviderIds || {};
                var keys = Object.keys(sourceIds).concat(Object.keys(localIds)).filter(function(k, i, all) { return all.indexOf(k) === i; }).sort();
                keys.forEach(function(key) {
                    rows.push(kit.compareRow('provider-' + key, key, sourceIds[key] != null ? String(sourceIds[key]) : '', localIds[key] != null ? String(localIds[key]) : ''));
                });
                if (keys.length === 0) rows.push(kit.compareRow('providers', t.tr('FieldProviderIds'), '', ''));
                return rows;
            },

            // listRows
            // The count and the names of a list, such as genres or people, each in name order.
            listRows: function(key, sourceList, localList) {
                var sorted = function(list) { return (Array.isArray(list) ? list : []).slice().sort(); };
                var source = sorted(sourceList);
                var local = sorted(localList);
                return [
                    kit.compareRow(key + '-count', t.tr('FieldCount'), String(source.length), String(local.length)),
                    kit.compareRow(key + '-items', t.tr('Items'), source.join(', '), local.join(', '))
                ];
            },

            // valueText
            // The words of a field's value: Yes or No, a date, a list, or the value, and empty for none.
            valueText: function(value, field) {
                if (field.isBoolean) return value === true ? t.tr('Yes') : value === false ? t.tr('No') : '';
                if (value === null || value === undefined || value === '') return '';
                if (Array.isArray(value)) return value.slice().sort().join(', ');
                if (field.isDate) {
                    var date = new Date(value);
                    return isNaN(date.getTime()) ? String(value) : date.toISOString().split('T')[0];
                }
                return String(value);
            },

            // segmentRows
            // One row for each media segment type on either side, with the times of each segment of that type.
            //
            // Inputs
            // source [object]: The segments the pool holds for the file, with a Segments list, or null.
            // local [object]: The segments the local segment table holds, with a Segments list, or null.
            //
            // Output
            // [object[]]: The rows, or a note when neither side has segments.
            segmentRows: function(source, local) {
                var listOf = function(value) { return value && Array.isArray(value.Segments) ? value.Segments : []; };
                var timesOf = function(value, type) {
                    return listOf(value).filter(function(s) { return s && s.Type === type; })
                        .map(function(s) { return t.format('LibraryRoute', formatSegmentTime(s.StartTicks), formatSegmentTime(s.EndTicks)); }).join(', ');
                };
                var types = listOf(source).concat(listOf(local)).filter(function(s) { return s && s.Type; }).map(function(s) { return s.Type; })
                    .filter(function(type, i, all) { return all.indexOf(type) === i; }).sort();
                if (!types.length) return [{ note: t.tr('EmptyNoMediaSegments') }];
                return types.map(function(type) {
                    var row = kit.compareRow('segment-' + type, type, timesOf(source, type), timesOf(local, type));
                    // With no segments from the source, the sync keeps what is here.
                    if (!source) row.values.after = row.values.local;
                    return row;
                });
            },

            // imageRows
            // One row for each image type on either side, with its count and size.
            imageRows: function(sourceImages, localImages) {
                var types = Object.keys(sourceImages || {}).concat(Object.keys(localImages || {}))
                    .filter(function(type, i, all) { return all.indexOf(type) === i; }).sort();
                if (!types.length) return [{ note: t.tr('EmptyNoImages') }];
                var describe = function(images, type) {
                    var list = images && Array.isArray(images[type]) ? images[type] : [];
                    var size = list.reduce(function(sum, img) { return sum + ((img && img.Size) || 0); }, 0);
                    return formatImageDisplay(size, list.length);
                };
                return types.map(function(type) {
                    return kit.compareRow('image-' + type, type, describe(sourceImages, type), describe(localImages, type));
                });
            },
        }
    });

    return MetadataSyncTableModule;
}
