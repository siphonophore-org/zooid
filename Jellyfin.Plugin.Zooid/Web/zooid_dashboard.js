// zooid_dashboard.js
// The Dashboard tool: one status card for the connections, one for the change queue, and one for each sync type, then
// Zooid's recent activity. A card opens the tool it sums up, and a sync type card opens that sync type's tool. The
// page only reads.

import * as zooidModule from './configurationpage?name=zooid_shared.js';

// SYNC_TYPES
// Each sync type in the order the sidebar lists them: its config switch, its status route, the tool it opens, the
// key the Statistics route names it by, its title's string key, and its icon, the same as its tool's.
var SYNC_TYPES = [
    { enable: 'EnableContentSync', route: 'Status', view: 'content', stats: 'Content', title: 'SyncTypeContent', icon: 'video_library' },
    { enable: 'EnableMetadataSync', route: 'MetadataStatus', view: 'metadata', stats: 'Metadata', title: 'LabelMetadata', icon: 'info' },
    { enable: 'EnablePeopleSync', route: 'PeopleStatus', view: 'people', stats: 'People', title: 'People', icon: 'recent_actors' }
];

// EMPTY_CHART
// The flat gray line a card shows when it has nothing to chart, so every card keeps the same shape and the cards in
// a row line up.
var EMPTY_CHART = { sparkline: [0, 0], sparklineColor: 'gray' };

// syncTypeCard
// Sums up one sync type. A type that is off says so and opens Settings. Failed rows win over pending ones.
//
// Inputs
// t [object]: The strings.
// type [object]: The sync type, from SYNC_TYPES.
// on [boolean]: Whether the sync type is on.
// status [object]: What its status route answered, or null when it could not be read.
// runs [object[]]: Its last scans from the Statistics route, oldest first, or nothing.
//
// Output
// [object]: The status card's options, with tool for the tool it opens.
export function syncTypeCard(t, type, on, status, runs) {
    var card = Object.assign({ icon: type.icon, title: t.tr(type.title) }, EMPTY_CHART);
    if (!on) {
        return Object.assign(card, { value: '\u2014', status: t.tr('Off'), statusColor: 'gray', detail: t.tr('DashboardTypeOff'), tool: 'settings' });
    }
    card.tool = type.view;
    if (!status) return Object.assign(card, { value: '\u2014', status: t.tr('HeaderError'), statusColor: 'red', detail: t.tr('DashboardLoadFailed') });
    var waiting = (status.Pending || 0) + (status.Queued || 0);
    var failed = status.Errored || 0;
    card.value = status.Synced || 0;
    card.valueLabel = t.tr('StatusSynced').toLowerCase();
    card.detail = t.format('DashboardCountsLine', waiting, failed);
    if (failed > 0) Object.assign(card, { status: t.tr('LabelFailed'), statusColor: 'red' });
    else if (waiting > 0) Object.assign(card, { status: t.tr('StatusPending'), statusColor: 'orange' });
    else Object.assign(card, { status: t.tr('StatusSynced'), statusColor: 'green' });
    if (runs && runs.length > 1) {
        card.sparkline = runs.map(function (run) { return (run.Added || 0) + (run.Updated || 0) + (run.Removed || 0); });
        delete card.sparklineColor;
    }
    return card;
}

// CONNECTION_KINDS
// Each part of the connections bar, with its color and the string that names it: blue for servers, teal for depots as
// the Depot badge on the Connections page, and gray for connections that are off.
var CONNECTION_KINDS = [
    { kind: 'server', color: 'blue', key: 'LabelServers' },
    { kind: 'depot', color: 'teal', key: 'LabelDepots' },
    { kind: 'off', color: 'gray', key: 'Off' }
];

// connectionState
// A connection's health before or after it is asked. A connection that is off or has no address needs no asking.
//
// Inputs
// server [object]: The connection's entry.
// check [object]: What Hints/CheckPeer answered, null when the ask failed, or undefined before it is asked.
//
// Output
// [string]: 'ok', 'noPlugin', 'down', 'disabled', or 'pending'.
export function connectionState(server, check) {
    if (server.IsEnabled === false) return 'disabled';
    if (!server.Url) return 'down';
    if (check === undefined) return 'pending';
    if (!check || !check.Reachable) return 'down';
    return check.HasPlugin ? 'ok' : 'noPlugin';
}

// connectionsCard
// Sums up the connections: how many are on, out of how many there are, with one bar split into servers, depots, and
// connections that are off. The status says when a connection waits to be answered, cannot be reached, or runs no Zooid.
//
// Inputs
// t [object]: The strings.
// config [object]: The plugin configuration.
// overview [object]: What the Connections route answered, or null when it could not be read.
// checks [object]: What Hints/CheckPeer answered for each connection, by key. A connection not in it is still being asked.
//
// Output
// [object]: The status card's options, with tool for the tool it opens.
export function connectionsCard(t, config, overview, checks) {
    var conns = ((config && config.Servers) || []).filter(function (s) { return !!(s && s.Identity && s.Identity.Accepted); });
    var on = conns.filter(function (s) { return s.IsEnabled !== false; }).length;
    var card = { icon: 'hub', title: t.tr('TabConnections'), value: on, tool: 'connections' };
    var waiting = ((overview && overview.Pending) || []).filter(function (p) { return !p.Ignored; }).length;
    if (!conns.length && !waiting) return Object.assign(card, EMPTY_CHART, { status: t.tr('Off'), statusColor: 'gray', detail: t.tr('DashboardNoConnections') });
    function isDepot(s) { return s.Identity.Role === 'Depot' || s.Identity.Role === 1; }
    var depots = conns.filter(isDepot).length;
    var kinds = conns.map(function (s) { return s.IsEnabled === false ? 'off' : isDepot(s) ? 'depot' : 'server'; });
    card.segments = CONNECTION_KINDS.map(function (part) {
        return { label: t.tr(part.key), value: kinds.filter(function (k) { return k === part.kind; }).length, color: part.color };
    });
    card.detail = t.plural(depots, 'DashboardConnectionsLineOne', 'DashboardConnectionsLineMany', on, conns.length);
    if (waiting > 0) return Object.assign(card, { status: t.plural(waiting, 'DashboardWaitingOne', 'DashboardWaitingMany'), statusColor: 'orange' });
    var states = conns.map(function (server) { return connectionState(server, (checks || {})[server.Key]); });
    if (states.indexOf('down') >= 0) return Object.assign(card, { status: t.tr('DashboardHealthDown'), statusColor: 'red' });
    if (states.indexOf('noPlugin') >= 0) return Object.assign(card, { status: t.tr('DashboardHealthNoPlugin'), statusColor: 'orange' });
    return Object.assign(card, { status: on ? t.tr('OptionEnabled') : t.tr('Off'), statusColor: on ? 'green' : 'gray' });
}

// queueCard
// Sums up the change queue as a column per state, in the colors of the Queue page's count cards. The number is
// everything in the columns.
//
// Inputs
// t [object]: The strings.
// hints [object]: What the Hints route answered, or null when it could not be read.
//
// Output
// [object]: The status card's options, with tool for the tool it opens.
export function queueCard(t, hints) {
    var card = { icon: 'swap_horiz', title: t.tr('ButtonQueue'), tool: 'queue' };
    if (!hints) return Object.assign(card, EMPTY_CHART, { value: '\u2014', status: t.tr('HeaderError'), statusColor: 'red', detail: t.tr('DashboardLoadFailed') });
    var counts = hints.OutboundCounts || {};
    var failing = hints.InboundFailingCount || 0;
    card.bars = [
        { label: t.tr('StatusGathering'), value: (hints.Gathering || []).length || hints.Pending || 0, color: 'gray' },
        { label: t.tr('StatusPending'), value: counts.Pending || 0, color: 'orange' },
        { label: t.tr('StatusSent'), value: counts.Sent || 0, color: 'blue' },
        { label: t.tr('StatusReceived'), value: hints.InboundCount || 0, color: 'purple' },
        { label: t.tr('LabelFailed'), value: counts.Failed || 0, color: 'red' }
    ];
    card.value = card.bars.reduce(function (sum, part) { return sum + part.value; }, 0);
    card.detail = t.format('DashboardQueueLine', hints.InboundCount || 0, failing);
    if (failing > 0 || counts.Failed > 0) return Object.assign(card, { status: t.tr('LabelFailed'), statusColor: 'red' });
    if (card.value > 0) return Object.assign(card, { status: t.tr('StatusPending'), statusColor: 'orange' });
    return Object.assign(card, { status: t.tr('PriorityIdle'), statusColor: 'gray' });
}

// ACTIVITY_ICONS
// The marker icon of each kind of activity log entry Zooid writes, by its type.
var ACTIVITY_ICONS = {
    'Zooid.HintsApplied': 'sync',
    'Zooid.HintsDropped': 'sync_disabled',
    'Zooid.HintsRetrying': 'sync_problem',
    'Zooid.PeerPaused': 'pause_circle',
    'Zooid.HintRejected': 'block',
    'Zooid.HintResent': 'replay',
    'ZooidAttention': 'report_problem'
};

// SEVERITY_STATUS
// The timeline status of an entry's severity: red for errors and orange for warnings. Other entries take none.
var SEVERITY_STATUS = { Critical: 'red', Error: 'red', Warning: 'orange' };

// activityItems
// Turns Zooid's activity log entries into timeline events, each with how long ago it happened, marked with its
// kind's icon, and with its severity when it is a warning or an error.
//
// Inputs
// entries [object[]]: What the Activity route answered, newest first, or null when it could not be read.
// shared [object]: The helper bag, for formatRelativeTime.
//
// Output
// [object[]]: Timeline items of { time, datetime, title, body, status, icon }.
export function activityItems(entries, shared) {
    return (Array.isArray(entries) ? entries : []).map(function (entry) {
        const item = {
            time: shared.formatRelativeTime(new Date(entry.Date)),
            datetime: entry.Date,
            title: entry.Name,
            icon: ACTIVITY_ICONS[entry.Type] || 'sync'
        };
        if (SEVERITY_STATUS[entry.Severity]) item.status = SEVERITY_STATUS[entry.Severity];
        if (entry.Overview) item.body = entry.Overview;
        return item;
    });
}

export default function (view) {
    'use strict';

    var apiRequest, getEl, requestFor;
    var grid = null;
    var timeline = null;

    var made = zooidModule.createZooidPage(view, {
        page: 'zooid_dashboard',
        bind: function (shared) { buildActivity(shared.t); },
        load: function () { load(); },
        onHide: function () { clear(); }
    });
    ({ apiRequest, getEl, requestFor } = made.shared.pageHelpers());

    function clear() {
        if (grid) grid.destroy();
        grid = null;
        var holder = getEl('dashboardCards');
        if (holder) holder.innerHTML = '';
    }

    // Builds the Recent activity section once, empty until the page loads its entries.
    function buildActivity(t) {
        timeline = zooidModule.createTimeline({ items: [], emptyText: t.tr('DashboardEmptyActivity') });
        const section = zooidModule.createCollapsibleSection({ title: t.tr('DashboardHeaderActivity'), icon: 'receipt_long', collapsible: false, content: timeline.element });
        getEl('dashboardActivity').appendChild(section.element);
    }

    // Reads a route, answering null when it fails, so one card that cannot load never hides the others.
    function read(path) {
        return apiRequest(path, 'GET').catch(function () { return null; });
    }

    function draw(cards) {
        clear();
        // The grid goes on the page before its cards, so its rows are balanced to the width they have.
        grid = zooidModule.createStatusCardGrid({ minWidth: 240 });
        getEl('dashboardCards').appendChild(grid.element);
        return grid.setCards(cards.map(function (card) {
            var options = Object.assign({}, card);
            delete options.tool;
            options.onClick = function () { zooidModule.openTool(view, card.tool); };
            return options;
        }));
    }

    // Asks each connection that is on whether it answers and runs Zooid, and redraws the health bar as each answer comes.
    // A later load drops the answers of an earlier one.
    var loads = 0;
    function checkConnections(config, overview, card) {
        var load = loads;
        var checks = {};
        var redraw = function () {
            if (load !== loads || !card) return;
            var next = connectionsCard(made.shared.t, config, overview, checks);
            if (next.segments) card.setSegments(next.segments);
        };
        ((config && config.Servers) || []).forEach(function (server) {
            if (server.IsEnabled === false || !made.shared.isConnected(server)) return;
            var request = requestFor(server);
            request.Mode = server.Mode === 1 ? 'Push' : server.Mode === 2 ? 'Sync' : (typeof server.Mode === 'string' ? server.Mode : 'Pull');
            apiRequest('Hints/CheckPeer', 'POST', request).then(function (result) {
                checks[server.Key] = result || null;
            }, function () {
                checks[server.Key] = null;
            }).then(redraw);
        });
    }

    function load() {
        const current = ++loads;
        var status = getEl('dashboardStatus');
        if (status) status.textContent = '';
        var t = made.shared.t;
        made.shared.getConfig().then(function (config) {
            var types = SYNC_TYPES.map(function (type) { return { type: type, on: !!config[type.enable] }; });
            return Promise.all([
                read('Hints'),
                read('Statistics'),
                Promise.all(types.map(function (entry) { return entry.on ? read(entry.type.route) : Promise.resolve(null); })),
                read('Activity'),
                read('Connections')
            ]).then(function (answers) {
                if (current !== loads) return;
                var stats = answers[1];
                var runsOf = function (key) {
                    var found = stats && stats.Types ? stats.Types.filter(function (type) { return type.Key === key; })[0] : null;
                    return found ? found.Runs : null;
                };
                var handles = draw([connectionsCard(t, config, answers[4], {}), queueCard(t, answers[0])].concat(types.map(function (entry, i) {
                    return syncTypeCard(t, entry.type, entry.on, answers[2][i], runsOf(entry.type.stats));
                })));
                checkConnections(config, answers[4], handles && handles[0]);
                timeline.setItems(activityItems(answers[3], made.shared));
            });
        }).catch(function () {
            clear();
            if (status) status.textContent = t.tr('ErrorDashboardLoad');
        });
    }
}
