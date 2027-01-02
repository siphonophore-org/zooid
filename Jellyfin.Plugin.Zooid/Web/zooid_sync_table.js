// zooid_sync_table.js
// The table kit every sync type tool is built from. Loaded by zooid_sync_page.js once the shared module is in.

import { createCompareTable, make, showFacts } from './configurationpage?name=zooid_shared.js';

// createSyncTableKit
// Builds the factory every sync type tool is built from, plus the row, health, and value helpers the views share.
//
// Inputs
// ctx [object]: The page context, with the view, the shared helper bag, the paginated table and dialog builders,
// and activePollIntervals, the list of running task pollers the page stops on viewhide.
//
// A module spec names its messages in spec.messages, as keys of the plugin's strings: startRefreshFailed,
// startSyncFailed, ignoredOne, ignoredMany, queuedOne, queuedMany, ignoreFailed, queueFailed, retryNone,
// retriedOne, retriedMany, retriedUnknown, retryFailed, statusUpdated, and statusFailed. A count fills {0},
// and statusUpdated takes the status name as {0}. Every other text in a spec arrives translated.
//
// Output
// [object]: A handle with createSyncTableModule, openSyncView, renderRowInfo, renderChangeBadges,
// parseJsonSafe, formatImageDisplay, showHealth, rowFacts, lastSyncFact, objectVersion, statusName,
// compareRow, and drawCompare.
export function createSyncTableKit(ctx) {
    'use strict';

    var view = ctx.view;
    var ZooidShared = ctx.shared;
    var createPaginatedTable = ctx.createPaginatedTable;
    var bindSidecar = ctx.bindSidecar;
    var _activePollIntervals = ctx.activePollIntervals;

    // Builds the module behind one sync type tool. Every tool shares the table setup, the status counts,
    // the Refresh and Sync buttons, retrying errors, the bulk and modal actions, and the page load.
    // A spec supplies what differs: element ids, endpoints, columns, health figures, and the detail
    // modal. A method the spec defines replaces the shared one of the same name.

    var BASE_STATUSES = ['Synced', 'Queued', 'Errored', 'Ignored'];

    // The string key of each status the kit names.
    var STATUS_KEYS = { Synced: 'StatusSynced', Queued: 'StatusQueued', Errored: 'StatusErrored', Ignored: 'StatusIgnored', Pending: 'StatusPending', Deleting: 'StatusDeleting' };

    // The bulk buttons of a table that names none. Each is an icon Stolon button in its variant, secondary unless it
    // names one, so the bar's buttons share a narrow screen's line evenly.
    var DEFAULT_BULK_BUTTONS = [
        { id: 'Ignore', title: ZooidShared.t.tr('ButtonIgnore'), icon: 'block', method: 'bulkIgnore' },
        { id: 'Queue', title: ZooidShared.t.tr('ButtonQueue'), icon: 'playlist_add', variant: 'primary', method: 'bulkQueue' }
    ];

    // statusName
    // Names a status in the viewer's language.
    //
    // Inputs
    // status [string]: The status as the server sends it, such as Queued.
    //
    // Output
    // [string]: The name, or the status itself when it has no string.
    function statusName(status) {
        return STATUS_KEYS[status] ? ZooidShared.t.tr(STATUS_KEYS[status]) : status;
    }

    // tr
    // Reads one of the plugin's strings.
    //
    // Inputs
    // key [string]: The string's key.
    //
    // Output
    // [string]: The text in the viewer's language.
    function tr(key) {
        return ZooidShared.t.tr(key);
    }

    // An element id under a view's prefix. The Content view has no prefix, so its ids start lowercase.
    function prefixedId(prefix, name) {
        return prefix ? prefix + name : name.charAt(0).toLowerCase() + name.slice(1);
    }

    function statusFilters(statuses) {
        return {
            options: statuses.map(function(s) { return { value: s, label: statusName(s) }; }),
            buildParams: function(filterValue) { return { status: filterValue }; }
        };
    }

    // lastSyncFact
    // The Last sync fact.
    //
    // Inputs
    // time [string]: When it last ran, if it did.
    //
    // Output
    // [object]: The fact, as showFacts takes it.
    function lastSyncFact(time) {
        return { label: tr('LabelLastSync'), value: time ? ZooidShared.formatRelativeTime(new Date(time)) : tr('Never') };
    }

    // showHealth
    // Shows a tool's facts under its counts, led by its last sync.
    //
    // Inputs
    // elementId [string]: The id of the place for them.
    // time [string]: When the tool last synced, if it did.
    // facts [object[]]: The facts after it.
    function showHealth(elementId, time, facts) {
        showFacts(view.querySelector('#' + elementId), [lastSyncFact(time)].concat(facts));
    }

    // rowFacts
    // The facts every sidecar opens with: the row's status, and the server it comes from and goes to.
    //
    // Inputs
    // status [string]: The status as the table names it.
    // statusClass [string]: The status whose color it takes, such as Pending-Deletion.
    // source [string]: The source server's name.
    // local [string]: This server's name.
    //
    // Output
    // [object[]]: The facts, as showFacts takes them.
    function rowFacts(status, statusClass, source, local) {
        return [
            { label: tr('HeaderStatus'), value: make('span', 'stolon-table-status-badge stolon-' + statusClass, null, status) },
            { label: tr('LabelServers'), value: ZooidShared.t.format('MappingArrow', source, local) }
        ];
    }

    // The name, second line, and error preview every Item column shows. Stolon draws the thumbnail from the column's image.
    function renderRowInfo(name, line, item, status, nameTitle) {
        var errorPreview = '';
        if (status === 'Errored' && item.ErrorMessage) {
            errorPreview = '<div class="zooid-item-error" title="' + ZooidShared.escapeHtml(item.ErrorMessage) + '">' +
                ZooidShared.escapeHtml(item.ErrorMessage) + '</div>';
        }
        var title = nameTitle === undefined ? name : nameTitle;
        return '<div class="zooid-item-info">' +
            '<div class="zooid-item-name"' + (title ? ' title="' + ZooidShared.escapeHtml(title) + '"' : '') + '>' + ZooidShared.escapeHtml(name) + '</div>' +
            (line === null ? '' : '<div class="zooid-item-path">' + ZooidShared.escapeHtml(line) + '</div>') +
            errorPreview +
            '</div>';
    }

    // The orange badges for the categories that differ, or a gray one when none do.
    function renderChangeBadges(changes) {
        if (changes.length === 0) {
            return ZooidShared.badge('gray', ZooidShared.t.tr('BadgeNoChanges'));
        }
        return changes.map(function(c) { return ZooidShared.badge('orange', c); }).join(' ');
    }

    function createSyncTableModule(spec) {
        var name = spec.name;
        var ids = {
            refresh: 'btnRefresh' + name + 'Items',
            sync: 'btnTrigger' + name + 'Sync',
            retry: 'btnRetry' + name + 'Errors',
            bulk: function(id) { return 'btn' + name + 'Bulk' + id; },
            modal: function(id) { return spec.modalButtonPrefix + id; }
        };
        var bulkButtons = spec.bulkButtons || DEFAULT_BULK_BUTTONS;

        var module = {
            table: null,            // PaginatedTable instance
            currentModalItem: null, // Row or detail shown in the modal
            _sidecar: null,          // The detail sidecar, opened by showDetail and closed by closeModal
            currentConfig: null,    // Plugin configuration, refreshed whenever the page is shown
            _initialized: false,
            _detailSeq: 0,          // Counts detail requests so only the newest reply fills the modal

            init: function(config) {
                if (this._initialized) return;
                this._initialized = true;

                var self = this;
                if (config !== undefined) {
                    self.currentConfig = config;
                }

                var options = {
                    containerId: spec.containerId,
                    endpoint: spec.listEndpoint,
                    columns: spec.columns(self),
                    selection: {
                        enabled: true,
                        idKey: spec.idKey || 'Id',
                        onSelectionChange: function(selectedIds) { self.updateBulkActionsVisibility(selectedIds.length); }
                    },
                    pagination: { pageSize: 50 },
                    filters: spec.filters || statusFilters(spec.filterStatuses || BASE_STATUSES),
                    actions: {
                        onRowClick: function(item) { self.showDetail(item); },
                        onReload: function() {
                            self.loadStatus();
                            self.loadHealthStats();
                        }
                    },
                    emptyState: { message: spec.emptyMessage }
                };
                if (spec.searchPlaceholder) {
                    options.search = { placeholder: spec.searchPlaceholder };
                } else if (spec.search) {
                    options.search = {};
                }
                if (spec.tableOptions) {
                    Object.assign(options, spec.tableOptions(self));
                }

                this.table = createPaginatedTable(view, ZooidShared, options);
                this._bindModuleEvents();
                this._injectBulkActions();
            },

            _bindModuleEvents: function() {
                var self = this;
                var bind = function(id, handler) { ZooidShared.bindClick(id, handler); };

                bind(ids.refresh, function() { self.runTask('refresh'); });
                bind(ids.sync, function() { self.runTask('sync'); });
                bind(ids.retry, function() { self.retryErrors(); });

                bind(ids.modal('Ignore'), function() { self.modalIgnore(); });
                bind(ids.modal('Queue'), function() { self.modalQueue(); });
                // The close button carries stolon-dialog-close, so the sidecar closes on it, on Escape, and on
                // a backdrop click alike, and every close runs the same refresh.
                self._sidecar = bindSidecar(spec.modalId, { root: view, onClose: function() { self._onModalClosed(); } });
                (spec.extraModalButtons || []).forEach(function(b) {
                    bind(ids.modal(b.id), function() { self[b.method](); });
                });
            },

            _injectBulkActions: function() {
                var self = this;
                var container = this.table.getBulkActionsContainer();
                if (!container) return;

                container.innerHTML = bulkButtons.map(function(b) {
                    return '<button is="emby-button" type="button" id="' + ids.bulk(b.id) + '" class="raised stolon-button stolon-' + (b.variant || 'secondary') +
                        '" title="' + ZooidShared.escapeHtml(b.title) + '" aria-label="' + ZooidShared.escapeHtml(b.title) + '" disabled><span class="material-icons" aria-hidden="true">' + b.icon + '</span></button>';
                }).join('');
                bulkButtons.forEach(function(b) {
                    container.querySelector('#' + ids.bulk(b.id)).addEventListener('click', function() { self[b.method](); });
                });
            },

            // Loads the status counts, the rows, and the health figures together.
            loadAll: function() {
                return Promise.all([this.loadStatus(), this.loadItems(), this.loadHealthStats()]);
            },

            loadStatus: function() {
                var self = this;
                return ZooidShared.apiRequest(spec.statusEndpoint, 'GET').then(function(status) {
                    self._showStatusCounts(status);
                }).catch(function() {
                    // The status endpoint is not available yet.
                });
            },

            _showStatusCounts: function(status) {
                BASE_STATUSES.forEach(function(s) {
                    var count = status[s] || 0;
                    var countEl = view.querySelector('#' + prefixedId(spec.prefix, s + 'Count'));
                    if (countEl) countEl.textContent = count;
                    var groupEl = view.querySelector('#' + prefixedId(spec.prefix, 'StatusGroup' + s));
                    if (groupEl) groupEl.setAttribute('title', ZooidShared.t.format('StatusCountTitle', statusName(s), count));
                });

                var retryBtn = view.querySelector('#' + ids.retry);
                if (retryBtn) retryBtn.classList.toggle('stolon-hidden', !(status.Errored > 0));
            },

            loadHealthStats: function() {
                if (!spec.loadHealth) return Promise.resolve();
                return spec.loadHealth.call(this).catch(function() {
                    // Health figures are informational.
                });
            },

            loadItems: function() {
                return this.table.reload();
            },

            // Starts the module's Refresh or Sync task and follows its progress on the button.
            runTask: function(kind) {
                var self = this;
                var task = spec.tasks[kind];
                var label = kind === 'refresh' ? ZooidShared.t.tr('Refresh') : ZooidShared.t.tr('TabSync');
                var btn = view.querySelector('#' + ids[kind]);
                if (!btn || !task) return;

                btn.disabled = true;
                btn.querySelector('span').textContent = ZooidShared.t.tr('StatusStarting');

                ZooidShared.apiRequest('Config/Tasks/' + task.key + '/Run', 'POST').then(function() {
                    _activePollIntervals.push(ZooidShared.pollTaskProgress(btn, task.key, label, function() {
                        self.loadAll();
                    }));
                }).catch(function() {
                    ZooidShared.syncStatus(tr(kind === 'refresh' ? spec.messages.startRefreshFailed : spec.messages.startSyncFailed), true);
                    btn.querySelector('span').textContent = label;
                    btn.disabled = false;
                });
            },

            retryErrors: function() {
                var self = this;
                return retryAllErrored(spec.retryEndpoint, spec.messages, function() {
                    return Promise.all([self.loadStatus(), self.loadItems()]);
                });
            },

            updateBulkActionsVisibility: function(count) {
                bulkButtons.forEach(function(b) {
                    var btn = view.querySelector('#' + ids.bulk(b.id));
                    if (btn) btn.disabled = count === 0;
                });
            },

            bulkIgnore: function() {
                var m = spec.messages;
                this._bulk('Ignore', function(n) { return ZooidShared.t.plural(n, m.ignoredOne, m.ignoredMany); }, tr(m.ignoreFailed));
            },

            bulkQueue: function() {
                var m = spec.messages;
                this._bulk('Queue', function(n) { return ZooidShared.t.plural(n, m.queuedOne, m.queuedMany); }, tr(m.queueFailed));
            },

            _bulk: function(action, done, failMessage) {
                var keys = this.table.getSelectedIds();
                if (keys.length === 0) return;

                var body = spec.selectionBody ? spec.selectionBody(keys) : { Ids: keys };
                this.postSelection(spec.itemsEndpoint + '/' + action, body, done(keys.length), failMessage);
            },

            // Posts an action on the selected rows and reloads. The done message may be a function of
            // the reply, and a null message shows nothing.
            postSelection: function(endpoint, body, doneMessage, failMessage) {
                var self = this;
                return ZooidShared.apiRequest(endpoint, 'POST', body).then(function(result) {
                    self.table.clearSelection();
                    self.loadStatus();
                    self.loadItems();
                    var message = typeof doneMessage === 'function' ? doneMessage(result) : doneMessage;
                    if (message) ZooidShared.syncStatus(message, false);
                }).catch(function(err) {
                    console.error(failMessage + ':', err);
                    ZooidShared.syncStatus(failMessage, true);
                });
            },

            // A status change can land after the admin already closed the modal, and still refreshes.
            closeModal: function() {
                if (this._sidecar.isOpen()) {
                    this._sidecar.close();
                } else {
                    this._onModalClosed();
                }
            },

            _onModalClosed: function() {
                this.currentModalItem = null;
                this._detailSeq++;
                this.table.refresh();
                this.loadStatus();
                this.loadHealthStats();
            },

            modalIgnore: function() {
                this.setModalStatus('Ignored');
            },

            modalQueue: function() {
                this.setModalStatus('Queued');
            },

            setModalStatus: function(status) {
                var self = this;
                var item = this.currentModalItem;
                if (!item) return;

                var request = spec.statusRequest(item, status);
                ZooidShared.apiRequest(request.endpoint, 'POST', request.body).then(function() {
                    self.closeModal();
                    ZooidShared.syncStatus(ZooidShared.t.format(spec.messages.statusUpdated, statusName(status)), false);
                }).catch(function(err) {
                    console.error('Failed to update status:', err);
                    ZooidShared.syncStatus(tr(spec.messages.statusFailed), true);
                });
            }
        };

        Object.keys(spec.methods || {}).forEach(function(key) {
            module[key] = spec.methods[key];
        });
        return module;
    }

    // Opens a view: learns the local server's name and the config, then loads the module.
    function openSyncView(module) {
        return ZooidShared.fetchLocalServerName().then(function() {
            return ZooidShared.getConfig();
        }).then(function(config) {
            module.init(config);
        }, function() {
            module.init(null);
        }).then(function() {
            return module.loadAll();
        });
    }

    // Parses a stored JSON value, or returns null when it is missing or not JSON. Some metadata values are
    // plain strings rather than JSON, so a failed parse is expected and is not logged.
    function parseJsonSafe(value) {
        if (!value || typeof value !== 'string') return null;
        try {
            return JSON.parse(value);
        } catch (e) {
            return null;
        }
    }

    // One image type as shown in a comparison cell. A size the server did not send shows as a count of
    // images, since "1 (0 B)" would read as an empty image when the image is fine.
    function formatImageDisplay(size, count) {
        if (count === 0) return '';
        if (!size) {
            return ZooidShared.t.plural(count, 'ImageCountOne', 'ImageCountMany');
        }
        var sizeStr = ZooidShared.formatSize(size);
        return count > 1 ? sizeStr + ' (' + count + ')' : sizeStr;
    }

    // Posts an empty id list with Status Errored to a module's Queue endpoint, which asks the server to
    // requeue every errored row itself. Listing ids from the page instead would only cover the rows that
    // happen to be loaded. The counts and rows reload whether or not the request worked, since the table
    // should show what the server holds now, and every promise in the chain is returned so nothing fails
    // without a status.
    function retryAllErrored(endpoint, messages, reload) {
        return ZooidShared.apiRequest(endpoint, 'POST', { Ids: [], Status: 'Errored' }).then(function(result) {
            var updated = result && typeof result.Updated === 'number' ? result.Updated : null;
            if (updated === 0) {
                ZooidShared.syncStatus(tr(messages.retryNone), false);
            } else if (updated !== null) {
                ZooidShared.syncStatus(ZooidShared.t.plural(updated, messages.retriedOne, messages.retriedMany), false);
            } else {
                ZooidShared.syncStatus(tr(messages.retriedUnknown), false);
            }
        }, function(err) {
            console.error('Retry of errored rows failed:', err);
            ZooidShared.syncStatus(tr(messages.retryFailed), true);
        }).then(function() {
            return reload();
        }).catch(function(err) {
            console.error('Reload after retry failed:', err);
        });
    }

    // objectVersion
    // Which server last edited an object and when, from Zooid/Hints/Version. An object no one has edited since
    // versions began shows as not recorded.
    //
    // Inputs
    // params [object]: The query that names the object.
    //
    // Output
    // [HTMLElement]: The text, which fills in once the answer arrives.
    function objectVersion(params) {
        var el = make('span', '', null, '\u2026');
        var query = Object.keys(params).filter(function (k) { return params[k]; }).map(function (k) {
            return encodeURIComponent(k) + '=' + encodeURIComponent(params[k]);
        }).join('&');
        ZooidShared.apiRequest('Hints/Version?' + query, 'GET').then(function (version) {
            if (!version || !version.Timestamp) {
                el.textContent = ZooidShared.t.tr('VersionNotRecorded');
                return;
            }
            var when = ZooidShared.formatRelativeTime(new Date(version.Timestamp));
            el.textContent = version.IsThisServer
                ? ZooidShared.t.format('VersionHere', when)
                : ZooidShared.t.format('VersionOnServer', when, version.ServerName || version.ServerId);
            el.title = new Date(version.Timestamp).toLocaleString();
        }).catch(function () {
            el.textContent = ZooidShared.t.tr('VersionNotRecorded');
        });
        return el;
    }

    // compareRow
    // One row of a sidecar's comparison: a property's value on the source, here, and after a sync, which takes the
    // source's.
    //
    // Inputs
    // key [string]: The row's key, unique in its table.
    // label [string]: The property's name.
    // source [string]: The value on the source, or empty for none.
    // local [string]: The value here, or empty for none.
    //
    // Output
    // [object]: The row, as createCompareTable takes it.
    function compareRow(key, label, source, local) {
        return { key: key, label: label, values: { source: source || '', local: local || '', after: source || '' } };
    }

    // drawCompare
    // Draws a sidecar's comparison of the source and this server into its holder, in place of the last one.
    //
    // Inputs
    // holder [HTMLElement]: The element the table goes in.
    // entries [object[]]: Rows from compareRow, { section } headings, and { note } lines.
    // sourceName [string]: The source server's name, over its column.
    // localName [string]: This server's name, over its column.
    //
    // Output
    // [object]: The table handle, or null without a holder.
    function drawCompare(holder, entries, sourceName, localName) {
        if (!holder) return null;
        if (holder.zooidCompare) holder.zooidCompare.destroy();
        holder.textContent = '';
        var table = createCompareTable({
            rows: entries,
            columns: [
                { key: 'source', label: sourceName },
                { key: 'local', label: localName },
                { key: 'after', label: ZooidShared.t.tr('ColumnAfterSync') }
            ],
            propertyHeader: ZooidShared.t.tr('ColumnProperty'),
            emptyText: ZooidShared.t.tr('EmptyNoSyncCategories')
        });
        holder.zooidCompare = table;
        holder.appendChild(table.element);
        return table;
    }

    return {
        createSyncTableModule: createSyncTableModule,
        openSyncView: openSyncView,
        renderRowInfo: renderRowInfo,
        renderChangeBadges: renderChangeBadges,
        showHealth: showHealth,
        rowFacts: rowFacts,
        lastSyncFact: lastSyncFact,
        parseJsonSafe: parseJsonSafe,
        formatImageDisplay: formatImageDisplay,
        objectVersion: objectVersion,
        statusName: statusName,
        compareRow: compareRow,
        drawCompare: drawCompare
    };
}
