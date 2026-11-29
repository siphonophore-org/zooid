// zooid_sync_queue.js
// The Change queue view. Built by zooid_queue.js once the shared module is in.

// The statuses a row can have, in the order the Status filter lists them, each with its string key and color.
export var QUEUE_STATUSES = [
    { value: 'Gathering', key: 'StatusGathering', color: 'gray' },
    { value: 'Pending', key: 'StatusPending', color: 'orange' },
    { value: 'Sent', key: 'StatusSent', color: 'blue' },
    { value: 'Received', key: 'StatusReceived', color: 'purple' },
    { value: 'Failed', key: 'LabelFailed', color: 'red' }
];

// destinationOptions
// The choices of the Destination filter: this server first, then every connection in rank order, servers and
// depots alike.
//
// Inputs
// config [object]: The plugin configuration, with Servers.
// t [object]: The strings.
// nameOf [function]: Names a connection as the other pages do.
//
// Output
// [object[]]: value and label for each choice.
export function destinationOptions(config, t, nameOf) {
    var options = [{ value: 'local', label: t.tr('ServerLocal') }];
    ((config && config.Servers) || []).forEach(function (server) {
        if (server && server.Key) options.push({ value: server.Key, label: nameOf(server) });
    });
    return options;
}

// createQueueModule
// Builds the Change queue view: the counts, the servers' delivery states, and the table of changes. It reads them
// again every few seconds while it is the view on screen, and the page stops it on viewhide.
//
// Inputs
// ctx [object]: The page context from zooid_queue.js: the view, the shared bag, confirmDialog, createPaginatedTable,
// and createDialogItem.
//
// Output
// [object]: A handle with init, load, startAutoRefresh, stopAutoRefresh, render, and the helpers that word a row.
export function createQueueModule(ctx) {
    'use strict';

    var view = ctx.view;
    var ZooidShared = ctx.shared;
    var confirmDialog = ctx.confirmDialog;
    // The page's strings, read through the bag so the loaded handle is always the one used.
    var t = {
        tr: function (key) { return ZooidShared.t.tr(key); },
        format: function () { return ZooidShared.t.format.apply(null, arguments); }
    };

    // keyed
    // Reads the string a map of keys names for a kind, or the fallback when the map has none.
    //
    // Inputs
    // keys [object]: String keys by kind.
    // kind [any]: The kind to name.
    // fallback [string]: The text when the map has no key for the kind.
    //
    // Output
    // [string]: The text in the viewer's language.
    function keyed(keys, kind, fallback) {
        return keys[kind] ? t.tr(keys[kind]) : fallback;
    }

    var QueueModule = {
        _timer: null,
        // A poll still in flight is not started again, and counts that have not changed are not drawn again.
        _loading: false,
        _signature: null,
        // Numbers every load so only the newest reply draws.
        _loadSeq: 0,
        _bound: false,
        _config: null,
        _data: null,
        _table: null,

        init: function () {
            var self = this;
            if (!this._bound) {
                this._bound = true;
                view.querySelector('#btnQueueRefresh').addEventListener('click', function () { self.load(true); });
                view.querySelector('#btnQueueRun').addEventListener('click', function () { self.runNow(); });
                view.querySelector('#btnQueueRetryFailed').addEventListener('click', function () { self.failedAction('Hints/Failed/Retry', 'POST', 'Retried', 'ToastFailedRetriedOne', 'ToastFailedRetriedMany'); });
                view.querySelector('#btnQueueDismissFailed').addEventListener('click', function () {
                    confirmDialog(t.tr('ConfirmDismissFailed'), {
                        title: t.tr('TitleDismissFailed'),
                        confirmText: t.tr('ButtonDismiss'),
                        destructive: true
                    }).then(function (confirmed) {
                        if (confirmed) self.failedAction('Hints/Failed', 'DELETE', 'Removed', 'ToastFailedDismissedOne', 'ToastFailedDismissedMany');
                    });
                });
                view.querySelector('#btnQueueUnmatchedDismiss').addEventListener('click', function () { self.dismissUnmatched(); });
            }
            this.ensureTable();
            this.load();
        },

        // ensureTable
        // Builds the table of changes once, with the Destination filter first and the Status filter second, and
        // gives the Destination filter the connections of the current config.
        //
        // Output
        // [object]: The table handle, or null without the table builder.
        ensureTable: function () {
            var self = this;
            if (!this._table && ctx.createPaginatedTable && view.querySelector('#queueTable')) {
                this._table = ctx.createPaginatedTable(view, ZooidShared, {
                    containerId: 'queueTable',
                    endpoint: 'Hints/Rows',
                    pagination: { pageSize: 50 },
                    search: { enabled: true, placeholder: t.tr('PlaceholderSearchQueue') },
                    filters: [
                        { name: 'filter', label: t.tr('LabelDestination'), options: destinationOptions(this._config, t, ZooidShared.serverDisplayName) },
                        { name: 'filter2', label: t.tr('LabelState'), options: QUEUE_STATUSES.map(function (s) { return { value: s.value, label: t.tr(s.key) }; }) }
                    ],
                    emptyState: { message: t.tr('EmptyQueue'), filteredMessage: t.tr('EmptyQueueMatch') },
                    columns: [
                        {
                            key: 'Title',
                            type: 'custom',
                            image: function (row) { return self._image(row); },
                            render: function (row) {
                                var esc = ZooidShared.escapeHtml;
                                var title = esc(row.Title || '') + (row.Subtitle ? ' · ' + esc(row.Subtitle) : '');
                                return '<div class="stolon-table-item-info"><div class="stolon-table-item-title">' + title + '</div>' +
                                    '<div class="stolon-table-item-sub">' + esc(self.subLine(row)) + '</div></div>';
                            }
                        },
                        {
                            key: 'Kind',
                            type: 'custom',
                            render: function (row) {
                                return ZooidShared.badge(QueueModule._kindColor(row.Kind), QueueModule._kindLabelTitle(row.Kind)) +
                                    (row.Recorded === false ? ' ' + ZooidShared.badge('gray', t.tr('BadgeProvider')) : '');
                            }
                        },
                        {
                            key: 'Details',
                            type: 'custom',
                            className: 'zooid-details-cell',
                            render: function (row) {
                                var meta = self.metaLine(row);
                                return meta.text ? '<span class="zooid-item-path' + (meta.error ? ' zooid-error' : '') + '">' + ZooidShared.escapeHtml(meta.text) + '</span>' : '';
                            }
                        },
                        { key: 'Status', type: 'status' }
                    ],
                    getDisplayStatus: function (row) { return self.statusText(row); },
                    getStatusClass: function (row) { return self.statusColor(row); },
                    actions: { onRowClick: function (row) { self.openRow(row); } }
                });
            } else if (this._table) {
                this._table.setFilterOptions(destinationOptions(this._config, t, ZooidShared.serverDisplayName), 'filter');
            }
            return this._table;
        },

        startAutoRefresh: function () {
            var self = this;
            this.stopAutoRefresh();
            this._timer = setInterval(function () { self.load(); }, 8000);
        },

        stopAutoRefresh: function () {
            if (this._timer) { clearInterval(this._timer); this._timer = null; }
        },

        // load
        // Reads the counts and the servers again and draws them, and reads the table again.
        //
        // Inputs
        // force [boolean]: Draws even when nothing changed, and starts even while a poll is in flight.
        //
        // Output
        // [Promise]: Settles once both reads are done.
        load: function (force) {
            var self = this;
            if (self._loading && !force) return Promise.resolve();
            self._loading = true;
            // A forced load can start while a poll is still in flight, and the poll's older reply must not land last.
            var seq = ++self._loadSeq;
            var counts = ZooidShared.apiRequest('Hints', 'GET').then(function (data) {
                if (seq !== self._loadSeq) return;
                var signature = JSON.stringify(data || {});
                if (!force && signature === self._signature) return;
                self._signature = signature;
                self._data = data || {};
                self.render();
            }).catch(function () {
                // Leave the last picture in place. The next tick tries again.
            });
            var rows = self._table ? Promise.resolve(self._table.refresh()).catch(function () { return null; }) : Promise.resolve();
            return Promise.all([counts, rows]).then(function () {
                // Only the newest load clears the flag.
                if (seq === self._loadSeq) self._loading = false;
            });
        },

        runNow: function () {
            var self = this;
            var btn = view.querySelector('#btnQueueRun');
            btn.disabled = true;
            ZooidShared.apiRequest('Hints/Run', 'POST').then(function () {
                return self.load(true);
            }).then(function () {
                ZooidShared.syncStatus(t.tr('ToastQueueRan'), false);
            }).catch(function () {
                ZooidShared.syncStatus(t.tr('ErrorQueueRun'), true);
            }).then(function () {
                btn.disabled = false;
            });
        },

        // Every failed row at once: sent again, or discarded. doneOne and doneMany are the keys of the result.
        failedAction: function (route, method, countKey, doneOne, doneMany) {
            var self = this;
            var buttons = [view.querySelector('#btnQueueRetryFailed'), view.querySelector('#btnQueueDismissFailed')];
            buttons.forEach(function (b) { b.disabled = true; });
            return ZooidShared.apiRequest(route, method).then(function (result) {
                return self.load(true).then(function () {
                    ZooidShared.syncStatus(ZooidShared.t.plural((result && result[countKey]) || 0, doneOne, doneMany), false);
                });
            }).catch(function () {
                ZooidShared.syncStatus(t.tr('ErrorQueueFailedAction'), true);
            }).then(function () {
                buttons.forEach(function (b) { b.disabled = false; });
            });
        },

        dismissUnmatched: function () {
            var self = this;
            var btn = view.querySelector('#btnQueueUnmatchedDismiss');
            btn.disabled = true;
            return ZooidShared.apiRequest('Hints/Unmatched', 'DELETE').then(function () {
                return self.load(true);
            }).catch(function () {
                ZooidShared.syncStatus(t.tr('ErrorDismissWarning'), true);
            }).then(function () {
                btn.disabled = false;
            });
        },

        // render
        // Draws the counts, the failed actions, each server's delivery state, and the unmatched warning.
        render: function () {
            var data = this._data || {};
            var peers = data.Peers || [];
            var counts = data.OutboundCounts || {};
            var count = function (state) { return counts[state] || 0; };
            view.querySelector('#queueGatheringCount').textContent = data.Pending || 0;
            view.querySelector('#queuePendingCount').textContent = count('Pending');
            view.querySelector('#queueSentCount').textContent = count('Sent');
            view.querySelector('#queueInboundCount').textContent = data.InboundCount || 0;
            view.querySelector('#queueFailedCount').textContent = count('Failed');
            view.querySelector('#queueFailedActions').classList.toggle('stolon-hidden', !(count('Failed') > 0 || data.InboundFailingCount > 0));

            var peerRow = view.querySelector('#queuePeerRow');
            peerRow.innerHTML = peers.map(function (p) {
                var paused = p.PausedUntil && new Date(p.PausedUntil) > new Date();
                var state = paused ? t.format('QueuePeerPaused', QueueModule._time(p.PausedUntil))
                    : p.LastAttempt ? t.format('QueuePeerDelivered', QueueModule._ago(p.LastAttempt)) : t.tr('QueuePeerNothingSent');
                var sends = p.Sends === null || p.Sends === undefined ? t.tr('QueuePeerSendsAll')
                    : p.Sends.length === 0 ? t.tr('QueuePeerSendsNone')
                    : t.format('QueuePeerSends', p.Sends.map(QueueModule._kindLabel).join(', '));
                return '<div class="zooid-health-card zooid-queue-peer-card">' +
                    '<span class="zooid-health-label">' + ZooidShared.escapeHtml(p.Name || p.Key) + '</span>' +
                    '<span class="zooid-health-value' + (paused ? ' zooid-paused' : '') + '">' + ZooidShared.escapeHtml(state) + '</span>' +
                    '<div class="zooid-queue-peer-reason">' + ZooidShared.escapeHtml(sends) + '</div>' +
                    (p.Reason ? '<div class="zooid-queue-peer-reason">' + ZooidShared.escapeHtml(p.Reason) + '</div>' : '') +
                    '</div>';
            }).join('');
            view.querySelector('#queuePeers').classList.toggle('stolon-hidden', peers.length === 0);

            var unmatchedEl = view.querySelector('#queueUnmatched');
            var unmatched = data.Unmatched || 0;
            unmatchedEl.classList.toggle('stolon-hidden', unmatched === 0);
            if (unmatched > 0) {
                unmatchedEl.querySelector('#queueUnmatchedText').textContent = data.LastUnmatched
                    ? ZooidShared.t.plural(unmatched, 'QueueUnmatchedLastOne', 'QueueUnmatchedLastMany', data.LastUnmatched)
                    : ZooidShared.t.plural(unmatched, 'QueueUnmatchedOne', 'QueueUnmatchedMany');
            }
        },

        // subLine
        // What a row changes and where it goes or came from, such as "metadata · To Den".
        subLine: function (row) {
            var where = row.Lane === 'Inbound' ? t.format('QueueFrom', row.PeerName || t.tr('QueueSomeServer'))
                : row.PeerName ? t.format('QueueTo', row.PeerName) : t.tr('QueueToEveryServer');
            return QueueModule._what(row.Kind) + ' · ' + where;
        },

        // metaLine
        // The row's detail: when it moved and when it goes next, or why its last try failed.
        //
        // Output
        // [object]: text, and error when the text is a failure.
        metaLine: function (row) {
            if (row.Status === 'Gathering') return { text: t.format('QueueMetaGathering', QueueModule._ago(row.At), QueueModule._countdown(row.DueAt)), error: false };
            if (row.Status === 'Failed') return { text: row.LastError || t.tr('QueueMetaRejected'), error: true };
            if (row.Parked) return { text: row.LastError || t.tr('QueueMetaParked'), error: false };
            if (row.Attempts > 0 && row.Status === 'Pending') return { text: t.format('QueueMetaRetryNext', row.LastError || t.tr('QueueMetaRetrying'), row.Attempts, QueueModule._time(row.NextAttempt)), error: true };
            if (row.Attempts > 0) return { text: t.format('QueueMetaAttempt', row.LastError || t.tr('QueueMetaRetrying'), row.Attempts), error: true };
            if (row.Status === 'Sent') return { text: t.format('QueueMetaAccepted', QueueModule._ago(row.At)), error: false };
            if (row.Status === 'Pending') return { text: t.tr('QueueMetaWaiting'), error: false };
            return { text: QueueModule._ago(row.At), error: false };
        },

        // statusText
        // The word of a row's status cell, the same word its card and the State filter use.
        statusText: function (row) {
            var found = QUEUE_STATUSES.find(function (s) { return s.value === row.Status; });
            return found ? t.tr(found.key) : String(row.Status || '');
        },

        // statusColor
        // The color of a row's status cell.
        statusColor: function (row) {
            var found = QUEUE_STATUSES.find(function (s) { return s.value === row.Status; });
            return found ? found.color : 'gray';
        },

        // openRow
        // Asks to discard a row's change, showing what it is, where it goes, and its status. A change still gathering
        // has nothing to discard yet.
        openRow: function (row) {
            var self = this;
            if (!row || row.RowId === null || row.RowId === undefined || row.Lane === 'Gathering') return Promise.resolve();
            var context = ctx.createDialogItem ? ctx.createDialogItem({ image: self._image(row), title: row.Title || '', subtitle: self.subLine(row) }) : null;
            var meta = self.metaLine(row);
            return confirmDialog(meta.text ? self.statusText(row) + ' · ' + meta.text : self.statusText(row), {
                title: t.tr('TitleDiscardChange'),
                context: context,
                confirmText: t.tr('ButtonDiscard'),
                destructive: true
            }).then(function (confirmed) {
                if (!confirmed) return;
                return ZooidShared.apiRequest('Hints/' + row.Lane + '/' + row.RowId, 'DELETE').then(function () {
                    ZooidShared.syncStatus(t.tr('ToastHintDiscarded'), false);
                    return self.load(true);
                }, function () {
                    ZooidShared.syncStatus(t.tr('ErrorDiscardHint'), true);
                });
            });
        },

        // _image
        // A row's thumbnail: the item here, or the item on the server that sent it, through the image proxy.
        _image: function (row) {
            if (row.ItemId) return ApiClient.getImageUrl(row.ItemId, { type: 'Primary', maxHeight: 128 });
            if (row.OriginItemId && row.PeerKey && ZooidShared.proxyImage) return ZooidShared.proxyImage(row.OriginItemId, false, row.PeerKey);
            return null;
        },

        _countdown: function (iso) {
            if (!iso) return '';
            var s = Math.round((new Date(iso) - Date.now()) / 1000);
            if (s <= 0) return t.tr('QueueSendingNow');
            return s < 120 ? t.format('QueueSendsInSeconds', s) : t.format('QueueSendsInMinutes', Math.round(s / 60));
        },

        _what: function (kind) {
            return keyed({ 0: 'KindWhatContent', 1: 'KindWhatMetadata', 2: 'KindWhatPeople',
                Content: 'KindWhatContent', Metadata: 'KindWhatMetadata', People: 'KindWhatPeople' }, kind, String(kind));
        },

        _kindLabel: function (kind) {
            return keyed({ Metadata: 'KindWhatMetadata', People: 'KindPeopleLower', Content: 'KindFilesLower' }, kind, String(kind).toLowerCase());
        },

        _kindLabelTitle: function (kind) {
            return keyed({ 0: 'File', 1: 'LabelMetadata', 2: 'Person',
                Content: 'File', Metadata: 'LabelMetadata', People: 'Person' }, kind, String(kind));
        },

        _kindColor: function (kind) {
            return { 0: 'orange', 1: 'blue', 2: 'green', Content: 'orange', Metadata: 'blue', People: 'green' }[kind] || 'gray';
        },

        _ago: function (iso) {
            if (!iso) return '';
            var seconds = Math.max(0, Math.round((Date.now() - new Date(iso).getTime()) / 1000));
            if (seconds < 60) return t.format('AgoSeconds', seconds);
            if (seconds < 3600) return t.format('AgoMinutes', Math.round(seconds / 60));
            if (seconds < 86400) return t.format('AgoHours', Math.round(seconds / 3600));
            return t.format('AgoDays', Math.round(seconds / 86400));
        },

        _time: function (iso) {
            if (!iso) return '';
            var d = new Date(iso);
            var diff = d.getTime() - Date.now();
            if (diff > 0 && diff < 86400000) {
                var minutes = Math.round(diff / 60000);
                return minutes < 1 ? t.tr('InUnderMinute') : minutes < 60 ? t.format('InMinutes', minutes) : t.format('InHours', Math.round(minutes / 60));
            }
            return d.toLocaleString();
        }
    };

    return QueueModule;
}
