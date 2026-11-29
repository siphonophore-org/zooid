// zooid_sync_people.js
// The People sync table and its detail modal. Built by zooid_sync_page.js from the page context
// and the table kit in zooid_sync_table.js.

// createPeopleSyncTableModule
// Builds the People tool: its table, status counts, health figures, and detail modal.
//
// Inputs
// ctx [object]: The page context from zooid_sync_page.js.
// kit [object]: The table kit from createSyncTableKit.
//
// Output
// [object]: The view's module, with table, currentConfig, init, loadAll, loadStatus, loadItems, and the
// modal and bulk actions.
export function createPeopleSyncTableModule(ctx, kit) {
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

    // statusText
    // Names a row status in the viewer's language, or Unknown when there is none.
    //
    // Inputs
    // status [string]: The status the server sent, such as Synced.
    //
    // Output
    // [string]: The status to show.
    function statusText(status) {
        return status ? kit.statusName(status) : t.tr('Unknown');
    }

    var PeopleSyncTableModule = createSyncTableModule({
        name: 'People',
        prefix: 'people',
        containerId: 'peopleSyncItemsTableContainer',
        listEndpoint: 'PeopleItems',
        statusEndpoint: 'PeopleStatus',
        itemsEndpoint: 'PeopleItems',
        retryEndpoint: 'PeopleItems/Queue',
        modalId: 'peopleSyncItemDetailModal',
        modalButtonPrefix: 'btnPeopleSyncModal',
        idKey: function(item) { return String(item.Id); },
        selectionBody: function(keys) { return { Ids: keys.map(function(k) { return parseInt(k, 10); }) }; },
        tasks: {
            refresh: { key: 'ZooidRefreshPeopleTable' },
            sync: { key: 'ZooidMissingPeople' }
        },
        messages: {
            startRefreshFailed: 'ErrorStartPeopleRefresh',
            startSyncFailed: 'ErrorStartPeopleSync',
            ignoredOne: 'ToastPeopleIgnoredOne',
            ignoredMany: 'ToastPeopleIgnoredMany',
            queuedOne: 'ToastPeopleQueuedOne',
            queuedMany: 'ToastPeopleQueuedMany',
            ignoreFailed: 'ErrorIgnorePeople',
            queueFailed: 'ErrorQueuePeople',
            retryNone: 'ToastNoErroredPeople',
            retriedOne: 'ToastErroredPeopleRetriedOne',
            retriedMany: 'ToastErroredPeopleRetriedMany',
            retriedUnknown: 'ToastErroredPeopleRetried',
            retryFailed: 'ErrorRetryPeople',
            statusUpdated: 'ToastPersonStatusUpdated',
            statusFailed: 'ErrorPersonStatusUpdate'
        },
        searchPlaceholder: t.tr('PlaceholderSearchPeople'),
        emptyMessage: t.tr('EmptyPeopleItems'),
        columns: function() {
            return [
                {
                    key: 'person',
                    label: t.tr('Person'),
                    type: 'custom',
                    className: 'stolon-table-cell-with-thumb',
                    image: function(item) { return ZooidShared.proxyImage(item.SourcePersonId, false, item.ServerKey); },
                    render: function(item) {
                        return renderRowInfo(item.PersonName || t.tr('Unknown'), null, item, item.Status, '');
                    }
                },
                {
                    key: 'changes',
                    label: t.tr('ColumnChanges'),
                    type: 'custom',
                    className: 'zooid-details-cell',
                    render: function(item) {
                        var changes = [];
                        if (item.HasChanges && item.HasMetadataChanges) changes.push(t.tr('LabelMetadata'));
                        if (item.HasChanges && item.HasImagesChanges) changes.push(t.tr('Images'));
                        return renderChangeBadges(changes);
                    }
                },
                { key: 'Status', label: t.tr('HeaderStatus'), type: 'status' }
            ];
        },
        loadHealth: function() {
            return ZooidShared.apiRequest('PeopleStatus', 'GET').then(function(status) {
                if (!status) return;
                setHealthLastSync('peopleHealthLastSync', status.LastSyncTime);
                setHealthCount('peopleHealthPersonCount', status.PersonCount || 0);
            });
        },
        statusRequest: function(item, status) {
            return { endpoint: 'PeopleItems/' + (status === 'Ignored' ? 'Ignore' : 'Queue'), body: { Ids: [item.Id] } };
        },
        methods: {
            showDetail: function(item) {
                this.showPersonDetail(item);
            },

            showPersonDetail: function(item) {
                var self = this;
                // Only the newest click may fill the modal. A slower reply for an earlier row, or one that
                // lands after the modal was closed, is dropped instead of showing the wrong person.
                var seq = ++self._detailSeq;

                ZooidShared.apiRequest('PeopleItems/' + item.Id).then(function(detail) {
                    if (seq !== self._detailSeq) return;
                    if (!detail) {
                        ZooidShared.syncStatus(t.tr('ErrorPersonNotFound'), true);
                        return;
                    }

                    self.currentModalItem = detail;

                    view.querySelector('#peopleSyncModalTitle').textContent = detail.PersonName || t.tr('Unknown');

                    var statusBadge = view.querySelector('#peopleSyncModalStatusBadge');
                    statusBadge.textContent = statusText(detail.Status);
                    statusBadge.className = 'stolon-table-status-badge ' + (detail.Status || 'unknown');

                    if (detail.LastSyncTime) {
                        view.querySelector('#peopleSyncModalLastSync').textContent =
                            ZooidShared.formatRelativeTime(new Date(detail.LastSyncTime));
                    } else {
                        view.querySelector('#peopleSyncModalLastSync').textContent = '-';
                    }
                    showObjectVersion('peopleSyncModalVersion', { kind: 'People', name: detail.PersonName });

                    var errorSection = view.querySelector('#peopleSyncModalErrorSection');
                    if (detail.Status === 'Errored' && detail.ErrorMessage) {
                        errorSection.classList.remove('stolon-hidden');
                        view.querySelector('#peopleSyncModalError').textContent = detail.ErrorMessage;
                    } else {
                        errorSection.classList.add('stolon-hidden');
                    }

                    var sourceServerName = ZooidShared.serverNameFor(self.currentConfig, detail.ServerKey);
                    var localServerName = ZooidShared.localServerName || t.tr('ServerLocal');
                    view.querySelector('#peopleSyncModalServerMapping').textContent = sourceServerName + ' \u2192 ' + localServerName;

                    var summaryHtml = '';
                    summaryHtml += ZooidShared.badge(detail.HasMetadataChanges ? 'orange' : 'green', t.format(detail.HasMetadataChanges ? 'BadgeCategoryChanges' : 'BadgeCategorySynced', t.tr('LabelMetadata')));
                    summaryHtml += ZooidShared.badge(detail.HasImagesChanges ? 'orange' : 'green', t.format(detail.HasImagesChanges ? 'BadgeCategoryChanges' : 'BadgeCategorySynced', t.tr('Images')));
                    view.querySelector('#peopleSyncModalChangesSummary').innerHTML = summaryHtml;

                    kit.drawCompare(view.querySelector('#peopleSyncModalCompare'), self.compareEntries(detail), sourceServerName, localServerName);

                    self._sidecar.open();
                }).catch(function(err) {
                    if (seq !== self._detailSeq) return;
                    console.error('Failed to load person detail:', err);
                    ZooidShared.syncStatus(t.tr('ErrorPersonDetailsLoad'), true);
                });
            },

            // compareEntries
            // The rows of the comparison: the person's fields, tags, and provider IDs, then the images, each with a
            // note on why it has changes when the rows alone do not show it.
            //
            // Inputs
            // detail [object]: The row's details.
            //
            // Output
            // [object[]]: The entries, as drawCompare takes them.
            compareEntries: function(detail) {
                var self = this;
                var source = parseJsonSafe(detail.SourceMetadataValue) || {};
                var local = parseJsonSafe(detail.LocalMetadataValue) || {};
                var entries = [{ section: t.tr('LabelMetadata') }];
                [
                    { key: 'Name', label: t.tr('Name') },
                    { key: 'OriginalTitle', label: t.tr('LabelOriginalTitle') },
                    { key: 'ForcedSortName', label: t.tr('FieldForcedSortName') },
                    { key: 'Overview', label: t.tr('Overview') },
                    { key: 'PremiereDate', label: t.tr('LabelBirthDate'), isDate: true },
                    { key: 'EndDate', label: t.tr('LabelDeathDate'), isDate: true },
                    { key: 'ProductionYear', label: t.tr('LabelYear') },
                    { key: 'LockData', label: t.tr('FieldLockItem') },
                    { key: 'LockedFields', label: t.tr('FieldLockedFields') },
                    { key: 'Tags', label: t.tr('Tags') }
                ].forEach(function(field) {
                    entries.push(kit.compareRow('field-' + field.key, field.label, self.valueText(source[field.key], field), self.valueText(local[field.key], field)));
                });
                var sourceIds = source.ProviderIds || {};
                var localIds = local.ProviderIds || {};
                var keys = Object.keys(sourceIds).concat(Object.keys(localIds)).filter(function(k, i, all) { return all.indexOf(k) === i; }).sort();
                keys.forEach(function(key) {
                    entries.push(kit.compareRow('provider-' + key, key, sourceIds[key] != null ? String(sourceIds[key]) : '', localIds[key] != null ? String(localIds[key]) : ''));
                });
                if (keys.length === 0) entries.push(kit.compareRow('providers', t.tr('FieldProviderIds'), '', ''));
                if (detail.HasMetadataChanges && detail.MetadataChangesDetail) entries.push({ note: t.format('NoteChanged', detail.MetadataChangesDetail) });

                entries.push({ section: t.tr('Images') });
                var sourceImages = parseJsonSafe(detail.SourceImagesValue) || {};
                var localImages = parseJsonSafe(detail.LocalImagesValue) || {};
                var types = Object.keys(sourceImages).concat(Object.keys(localImages)).filter(function(k, i, all) { return all.indexOf(k) === i; }).sort();
                var describe = function(images, type) {
                    var list = Array.isArray(images[type]) ? images[type] : [];
                    return formatImageDisplay(list.reduce(function(sum, img) { return sum + ((img && img.Size) || 0); }, 0), list.length);
                };
                types.forEach(function(type) {
                    entries.push(kit.compareRow('image-' + type, type, describe(sourceImages, type), describe(localImages, type)));
                });
                if (!types.length) entries.push({ note: t.tr('EmptyNoImages') });
                if (detail.HasImagesChanges && detail.ImagesChangesDetail) entries.push({ note: t.format('NoteChanged', detail.ImagesChangesDetail) });
                return entries;
            },

            // valueText
            // The words of a field's value: a date, a list in name order, Yes or No, or the value, and empty for none.
            valueText: function(value, field) {
                if (value === null || value === undefined || value === '') return '';
                if (field && field.isDate) {
                    var date = new Date(value);
                    return isNaN(date.getTime()) ? String(value) : date.toISOString().split('T')[0];
                }
                if (Array.isArray(value)) return value.slice().sort().join(', ');
                if (typeof value === 'boolean') return value ? t.tr('Yes') : t.tr('No');
                if (typeof value === 'object') return JSON.stringify(value);
                return String(value);
            },
        }
    });

    return PeopleSyncTableModule;
}
