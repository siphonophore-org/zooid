// zooid_history.js
// The History tool: counts of what is kept in step, what is wrong with a match, and a table of the synced files.

import * as zooidModule from './configurationpage?name=zooid_shared.js';

export default function (view) {
    'use strict';

    var TASK = 'ZooidHistory';
    var table = null;
    var poll = null;

    var made = zooidModule.createZooidPage(view, {
        page: 'zooid_history',
        bind: bindPage,
        load: show,
        onHide: hide
    });
    var shared = made.shared;
    var tr = function (key) { return shared.t.tr(key); };
    var format = function () { return shared.t.format.apply(shared.t, arguments); };

    // el
    // Finds one of the page's elements by its ID.
    function el(id) {
        return view.querySelector('#' + id);
    }

    // bindPage
    // Wires the two buttons. Stolon calls it once, the first time the page shows.
    function bindPage() {
        el('btnRefreshHistory').addEventListener('click', refresh);
        el('btnSyncHistory').addEventListener('click', sync);
    }

    // show
    // Reads the counts and the rows, building the table the first time.
    function show() {
        loadStatus();
        if (table) {
            table.reconnectObserver();
            table.refresh().catch(function () { return null; });
            return;
        }
        fetchUsers().then(function (users) {
            if (!table) buildTable(users);
        });
    }

    // hide
    // Stops the task poller and the table's scroll observer.
    function hide() {
        if (poll && poll.cancel) poll.cancel();
        poll = null;
        if (table) table.disconnectObserver();
    }

    // fetchUsers
    // Reads the matched users here, for the table's filter. A failed read leaves the filter empty.
    function fetchUsers() {
        return Promise.all([shared.getConfig(), window.ApiClient.getUsers()]).then(function (answers) {
            var matched = {};
            (answers[0].Servers || []).forEach(function (server) {
                (server.HistoryMatches || []).forEach(function (match) { matched[zooidModule.idKey(match.LocalUserId)] = true; });
            });
            return (answers[1] || []).filter(function (user) { return matched[zooidModule.idKey(user.Id)]; });
        }).catch(function () { return []; });
    }

    // buildTable
    // Builds the table of synced files and loads its first page.
    //
    // Inputs
    // users [object[]]: The users here the filter offers.
    function buildTable(users) {
        table = zooidModule.createPaginatedTable(view, shared, {
            containerId: 'historyTable',
            endpoint: 'Sync/History/Items',
            pagination: { pageSize: 50 },
            search: { enabled: true, placeholder: tr('PlaceholderSearchHistory') },
            filters: { label: tr('LabelUser'), options: users.map(function (user) { return { value: user.Id, label: user.Name }; }) },
            emptyState: { message: tr('EmptyHistoryItems'), filteredMessage: tr('EmptyHistoryMatch') },
            columns: [
                {
                    key: 'Name',
                    type: 'custom',
                    render: function (item) {
                        return '<div class="stolon-table-item-info"><div class="stolon-table-item-title">' + shared.escapeHtml(item.Name) + '</div>' +
                            '<div class="stolon-table-item-sub">' + shared.escapeHtml(describe(item)) + '</div></div>';
                    }
                },
                {
                    key: 'Badges',
                    type: 'custom',
                    render: function (item) { return item.Favorite ? shared.badge('pink', tr('Favorite')) : ''; }
                },
                { key: 'State', type: 'status' }
            ],
            getDisplayStatus: function (item) { return tr(stateOf(item).key); },
            getStatusClass: function (item) { return stateOf(item).color; }
        });
        table.load().catch(function () { shared.setStatus('historyStatus', tr('ErrorLoadHistory'), true, { timeout: 0 }); });
    }

    // describe
    // Says who a row is about, on which connection, and when they last played it.
    function describe(item) {
        var who = item.SourceUserName && item.SourceUserName !== item.UserName ? item.UserName + ' (' + item.SourceUserName + ')' : item.UserName;
        return [who, item.ServerName, item.LastPlayed ? shared.formatRelativeTime(new Date(item.LastPlayed)) : ''].filter(Boolean).join(' · ');
    }

    // stateOf
    // Gives a row's label and color: where someone stopped comes first, then watched, then neither.
    function stateOf(item) {
        if (item.PositionTicks > 0) return { key: 'LabelInProgress', color: 'orange' };
        return item.Played ? { key: 'Watched', color: 'green' } : { key: 'LabelNotWatched', color: 'gray' };
    }

    // loadStatus
    // Reads the counts and shows a note for each match that failed.
    function loadStatus() {
        return shared.apiRequest('Sync/History/Status', 'GET').then(function (status) {
            el('historySyncedCount').textContent = status.Synced || 0;
            el('historyWatchedCount').textContent = status.Watched || 0;
            el('historyInProgressCount').textContent = status.InProgress || 0;
            el('historyErroredCount').textContent = status.Errored || 0;
            zooidModule.showFacts(el('historyFacts'), [
                { label: tr('LabelLastSync'), value: status.LastSyncTime ? shared.formatRelativeTime(new Date(status.LastSyncTime)) : tr('Never') },
                { label: tr('HeaderMatchedUsers'), value: zooidModule.countFact((status.Matches || []).length) }
            ]);
            var problems = el('historyProblems');
            problems.textContent = '';
            (status.Matches || []).filter(function (match) { return match.Problem; }).forEach(function (match) {
                problems.appendChild(zooidModule.make('div', 'stolon-callout-warn', null, format('HistoryProblemLine', match.SourceUserName, match.ServerName, match.Problem)));
            });
        }).catch(function () {
            shared.setStatus('historyStatus', tr('ErrorLoadHistory'), true, { timeout: 0 });
        });
    }

    // refresh
    // Reads the counts and the rows again.
    function refresh() {
        loadStatus();
        if (table) table.refresh().catch(function () { return null; });
    }

    // sync
    // Starts the full sync, shows its progress on the button, and reads everything again once it ends.
    function sync() {
        var button = el('btnSyncHistory');
        button.disabled = true;
        shared.apiRequest('Config/Tasks/' + TASK + '/Run', 'POST').then(function () {
            poll = shared.pollTaskProgress(button, TASK, tr('TabSync'), refresh);
        }).catch(function () {
            button.disabled = false;
            shared.setStatus('historyStatus', tr('ErrorStartHistorySync'), true, { timeout: 0 });
        });
    }
}
