// zooid_sync_queue.test.mjs
// Tests for zooid_sync_queue.js: the table of changes with its Destination and Status filters, the words and colors a
// row shows, discarding a change, the counts and servers, and the actions on failed changes.

import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { createSyncContext, loadScript, flush, statusText } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};
globalThis.setInterval = function () { return 1; };
globalThis.clearInterval = function () {};

var QUEUE_IDS = ['queuePendingCount', 'queueSentCount', 'queueFailedCount', 'queueFailedActions', 'queueInboundCount',
    'queueGatheringCount', 'queuePeers', 'queueUnmatched', 'queueTable'];

var env;
var mod;
var queue;
var confirmAnswer;
var confirmed;
var tableOptions;
var refreshed;
var realNow = Date.now;

// build
// Creates a queue module over a view that holds every element the queue draws into, with a table builder that keeps
// the options it was given.
async function build() {
    confirmAnswer = true;
    confirmed = [];
    tableOptions = null;
    refreshed = 0;
    env = await createSyncContext(QUEUE_IDS, {
        confirmDialog: function (message, options) { confirmed.push({ message: message, options: options }); return Promise.resolve(confirmAnswer); },
        createPaginatedTable: function (view, shared, options) {
            tableOptions = options;
            return {
                refresh: function () { refreshed++; return Promise.resolve(null); },
                setFilterOptions: function (options, name) { tableOptions.filters.find(function (f) { return f.name === name; }).options = options; },
                reconnectObserver: function () {},
                disconnectObserver: function () {}
            };
        }
    });
    env.view.querySelector('#queueUnmatched').appendChild(env.page.dom.el('span', { id: 'queueUnmatchedText' }));
    ['btnQueueRefresh', 'btnQueueRun', 'btnQueueRetryFailed', 'btnQueueDismissFailed', 'btnQueueUnmatchedDismiss'].forEach(function (id) {
        env.view.appendChild(env.page.dom.el('button', { id: id }));
    });
    env.ctx.page = { createPoller: function (fn, ms, opts) { return env.shared.createPoller(fn, ms, opts); } };
    mod = await loadScript('zooid_sync_queue.js');
    queue = mod.createQueueModule(env.ctx);
}

beforeEach(async function () {
    Date.now = realNow;
    await build();
});

var DEN = { Key: 'den', Name: 'Den', Identity: { ServerId: 'd1' } };
var LOFT = { Key: 'loft', Name: 'Loft', Identity: { ServerId: 'l1', Role: 'Depot' } };

test('_what names the kind of change in words, by name', function () {
    assert.equal(queue._what('Metadata'), 'metadata');
    assert.equal(queue._what('Content'), 'new file');
    assert.equal(queue._what('People'), 'biography and images');
    assert.equal(queue._what('Strange'), 'Strange');
});

test('_kindLabel and _kindLabelTitle name a kind for the list and for a badge', function () {
    assert.equal(queue._kindLabel('People'), 'people');
    assert.equal(queue._kindLabel('Unknown'), 'unknown');
    assert.equal(queue._kindLabelTitle('People'), 'Person');
    assert.equal(queue._kindLabelTitle('Content'), 'File');
    assert.equal(queue._kindLabelTitle('Other'), 'Other');
});

test('_kindColor gives each kind one badge color and gray to an unknown one', function () {
    assert.equal(queue._kindColor('Content'), 'orange');
    assert.equal(queue._kindColor('Metadata'), 'blue');
    assert.equal(queue._kindColor('People'), 'green');
    assert.equal(queue._kindColor('Other'), 'gray');
});

test('_when says how far a moment is from now, back or ahead, and nothing for none', function () {
    Date.now = function () { return Date.parse('2026-01-10T12:00:00Z'); };
    assert.equal(queue._when('2026-01-10T11:59:50Z'), 'just now');
    assert.equal(queue._when('2026-01-10T11:50:00Z'), '10 minutes ago');
    assert.equal(queue._when('2026-01-10T09:00:00Z'), '3 hours ago');
    assert.equal(queue._when('2026-01-10T12:30:00Z'), 'in 30 minutes');
    assert.equal(queue._when(''), '');
});

test('_countdown gives the time left as a clock, and nothing once it is due', function () {
    Date.now = function () { return Date.parse('2026-01-10T12:00:00Z'); };
    assert.equal(queue._countdown('2026-01-10T12:00:45Z'), '0:45');
    assert.equal(queue._countdown('2026-01-10T12:05:00Z'), '5:00');
    assert.equal(queue._countdown('2026-01-10T11:59:00Z'), null);
    assert.equal(queue._countdown(''), null);
});

test('destinationOptions lists this server first, then every connection in rank order', function () {
    var t = { tr: function (key) { return key === 'ServerLocal' ? 'Local' : key; } };
    var options = mod.destinationOptions({ Servers: [DEN, LOFT] }, t, function (s) { return s.Name; });
    assert.deepEqual(options, [{ value: 'local', label: 'Local' }, { value: 'den', label: 'Den' }, { value: 'loft', label: 'Loft' }]);
    assert.deepEqual(mod.destinationOptions(null, t, String), [{ value: 'local', label: 'Local' }]);
});

test('init builds one table on the rows route, with Destination first and State second, and reads it', async function () {
    queue._config = { Servers: [DEN, LOFT] };
    queue.init();
    await flush();
    assert.equal(tableOptions.endpoint, 'Hints/Rows');
    assert.equal(tableOptions.containerId, 'queueTable');
    assert.deepEqual(tableOptions.filters.map(function (f) { return f.name; }), ['filter', 'filter2']);
    assert.equal(tableOptions.filters[0].label, 'Destination');
    assert.deepEqual(tableOptions.filters[0].options.map(function (o) { return o.label; }), ['Local', 'Den', 'Loft']);
    assert.deepEqual(tableOptions.filters[1].options.map(function (o) { return o.value; }), ['Gathering', 'Pending', 'Sent', 'Received', 'Failed']);
    assert.deepEqual(tableOptions.filters[1].options.map(function (o) { return o.label; }), ['Gathering', 'Pending', 'Sent', 'Received', 'Failed']);
    assert.equal(tableOptions.search.placeholder, 'Search changes');
    assert.equal(tableOptions.emptyState.filteredMessage, 'No changes match.');
    assert.equal(refreshed, 1);
});

test('ensureTable gives the Destination filter the connections of a newer config', async function () {
    queue._config = { Servers: [DEN] };
    queue.init();
    queue._config = { Servers: [DEN, LOFT] };
    queue.ensureTable();
    assert.deepEqual(tableOptions.filters[0].options.map(function (o) { return o.value; }), ['local', 'den', 'loft']);
});

test('each status shows the word its card uses, in its color', function () {
    assert.deepEqual(['Gathering', 'Pending', 'Sent', 'Received', 'Failed'].map(function (s) { return queue.statusText({ Status: s, Attempts: 3, Parked: true }); }),
        ['Gathering', 'Pending', 'Sent', 'Received', 'Failed']);
    assert.deepEqual(['Gathering', 'Pending', 'Sent', 'Received', 'Failed', 'Odd'].map(function (s) { return queue.statusColor({ Status: s }); }),
        ['gray', 'orange', 'blue', 'purple', 'red', 'gray']);
});

test('a row says what it changes and where it goes, or where it came from', function () {
    assert.equal(queue.subLine({ Lane: 'Outbound', Kind: 'Metadata', PeerName: 'Den' }), 'metadata · to Den');
    assert.equal(queue.subLine({ Lane: 'Inbound', Kind: 'Content', PeerName: 'Loft' }), 'new file · from Loft');
    assert.equal(queue.subLine({ Lane: 'Inbound', Kind: 'Content' }), 'new file · from a server');
    assert.equal(queue.subLine({ Lane: 'Gathering', Kind: 'People' }), 'biography and images · to every server');
});

test('the detail of a row is its failure while it failed or retries, and when it moved and goes next otherwise', function () {
    Date.now = function () { return Date.parse('2026-01-10T12:00:00Z'); };
    assert.deepEqual(queue.metaLine({ Status: 'Failed', LastError: 'refused' }), { text: 'refused', error: true });
    assert.deepEqual(queue.metaLine({ Status: 'Failed' }), { text: 'Rejected', error: true });
    assert.deepEqual(queue.metaLine({ Status: 'Pending', Attempts: 2, LastError: 'timed out', NextAttempt: '2026-01-10T12:30:00Z' }), { text: 'timed out, attempt 2, next try in 30 minutes', error: true });
    assert.deepEqual(queue.metaLine({ Status: 'Received', Attempts: 1 }), { text: 'Retrying, attempt 1', error: true });
    assert.deepEqual(queue.metaLine({ Status: 'Pending', Attempts: 0 }), { text: 'Waiting for delivery', error: false });
    assert.equal(queue.metaLine({ Status: 'Gathering', At: '2026-01-10T11:59:30Z', DueAt: '2026-01-10T12:00:45Z' }).text, 'Edited just now, sends in 0:45');
    assert.equal(queue.metaLine({ Status: 'Gathering', At: '2026-01-10T11:50:00Z', DueAt: '2026-01-10T11:59:00Z' }).text, 'Edited 10 minutes ago, sending now');
    assert.deepEqual(queue.metaLine({ Status: 'Sent', Attempts: 1, At: '2026-01-10T11:50:00Z' }), { text: 'Accepted 10 minutes ago', error: false });
    assert.equal(queue.metaLine({ Status: 'Received', Parked: true }).text, 'Waiting for the item to arrive here');
    assert.equal(queue.metaLine({ Status: 'Received', Parked: true, LastError: 'waits for the film' }).text, 'waits for the film');
});

test('the cells of the table escape what the other server sent', function () {
    queue._config = { Servers: [] };
    queue.init();
    var row = { Lane: 'Outbound', Status: 'Failed', Kind: 'Metadata', Title: '<b>x</b>', PeerName: '<i>y</i>', LastError: '<script>', Recorded: false };
    var html = tableOptions.columns.map(function (c) { return c.render ? c.render(row) : ''; }).join('');
    assert.equal(html.indexOf('<b>'), -1);
    assert.equal(html.indexOf('<i>'), -1);
    assert.equal(html.indexOf('<script>'), -1);
    assert.match(html, /zooid-item-error/);
    assert.match(html, /Provider/);
});

test('the thumbnail of a row is the item here, or the item of the sender through the image proxy', function () {
    queue._config = { Servers: [] };
    queue.init();
    var image = tableOptions.columns[0].image;
    assert.equal(image({ ItemId: 'abc' }), '/image/abc');
    assert.equal(image({}), null);
    assert.notEqual(image({ OriginItemId: 'o1', PeerKey: 'den' }), null);
});

test('opening a row asks to discard it, and Discard deletes it from its lane and reports it', async function () {
    await queue.openRow({ Lane: 'Outbound', RowId: 5, Status: 'Pending', Kind: 'Metadata', Title: 'Film', PeerName: 'Den', Attempts: 0 });
    await flush();
    assert.equal(confirmed.length, 1);
    assert.equal(confirmed[0].options.title, 'Discard change');
    assert.equal(confirmed[0].options.destructive, true);
    var del = env.page.requests.find(function (r) { return r.type === 'DELETE'; });
    assert.equal(del.url, 'Zooid/Hints/Outbound/5');
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'Hint discarded.');
});

test('a declined discard sends nothing, a failed one says so, and a gathering row opens nothing', async function () {
    confirmAnswer = false;
    await queue.openRow({ Lane: 'Inbound', RowId: 7, Status: 'Received', Kind: 'Content' });
    await flush();
    assert.equal(env.page.requests.filter(function (r) { return r.type === 'DELETE'; }).length, 0);
    confirmAnswer = true;
    env.responses.push(new Error('refused'));
    await queue.openRow({ Lane: 'Inbound', RowId: 7, Status: 'Received', Kind: 'Content' });
    await flush();
    assert.equal(env.page.requests.find(function (r) { return r.type === 'DELETE'; }).url, 'Zooid/Hints/Inbound/7');
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'Could not discard the hint.');
    var before = confirmed.length;
    await queue.openRow({ Lane: 'Gathering', RowId: null, Status: 'Gathering', Kind: 'Metadata' });
    assert.equal(confirmed.length, before);
});

test('render fills the counts and shows the unmatched warning', function () {
    queue._data = { OutboundCounts: { Pending: 3, Sent: 2, Failed: 1 }, InboundCount: 4, Pending: 1, Peers: [], Unmatched: 2, LastUnmatched: 'Film.mkv' };
    queue.render();
    var text = function (id) { return env.view.querySelector('#' + id).textContent; };
    assert.deepEqual(['queueGatheringCount', 'queuePendingCount', 'queueSentCount', 'queueInboundCount', 'queueFailedCount'].map(text), ['1', '3', '2', '4', '1']);
    assert.equal(env.view.querySelector('#queueFailedActions').classList.contains('stolon-hidden'), false);
    assert.equal(env.view.querySelector('#queueUnmatched').classList.contains('stolon-hidden'), false);
    assert.match(env.view.querySelector('#queueUnmatchedText').textContent, /^2 local changes matched no library mapping/);
    assert.equal(env.view.querySelector('#queuePeers').classList.contains('stolon-hidden'), true);
});

test('render draws a card for each server with what it is sent', function () {
    queue._data = { Peers: [{ Key: 'k1', Name: 'Alpha', Sends: ['Metadata'] }, { Key: 'k2', Name: 'Beta', Sends: [] }] };
    queue.render();
    var cards = env.view.querySelector('#queuePeers').textContent;
    assert.match(cards, /Alpha/);
    assert.match(cards, /Sends metadata/);
    assert.match(cards, /Sends nothing: every module is off there/);
    assert.equal(env.view.querySelector('#queuePeers').classList.contains('stolon-hidden'), false);
});

test('a server that is paused shows when it resumes, in the paused color', function () {
    queue._data = { Peers: [{ Key: 'k1', Name: 'Alpha', PausedUntil: new Date(Date.now() + 600000).toISOString(), Sends: null }] };
    queue.render();
    var cards = env.view.querySelector('#queuePeers').textContent;
    assert.ok(env.view.querySelector('#queuePeers .stolon-badge').classList.contains('stolon-red'));
    assert.match(cards, /Paused, resumes in 10 minutes/);
    assert.match(cards, /Sends everything until the server says what it applies/);
});

test('failedAction posts to its route and says how many changes it handled', async function () {
    var retry = env.view.querySelector('#btnQueueRetryFailed');
    env.responses.push({ Retried: 2 });
    env.responses.push({});
    var done = queue.failedAction('Hints/Failed/Retry', 'POST', 'Retried', 'ToastFailedRetriedOne', 'ToastFailedRetriedMany');
    assert.equal(retry.disabled, true);
    await done;
    await flush();
    assert.equal(env.page.requests.find(function (r) { return r.url === 'Zooid/Hints/Failed/Retry'; }).type, 'POST');
    assert.equal(statusText(env.view.querySelector('#syncStatus')), '2 failed changes tried again.');
    assert.equal(retry.disabled, false);
});

test('failedAction says what could not be done and points to the server log', async function () {
    env.responses.push(new Error('refused'));
    await queue.failedAction('Hints/Failed', 'DELETE', 'Removed', 'one', 'many');
    await flush();
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'Could not finish that. See the server log.');
});

test('runNow delivers what was due and reports it', async function () {
    var button = env.view.querySelector('#btnQueueRun');
    queue.runNow();
    assert.equal(button.disabled, true);
    await flush();
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'Delivered and applied what was due.');
    assert.equal(button.disabled, false);
});

test('the Dismiss failed button asks first and sends nothing when the question is declined', async function () {
    confirmAnswer = false;
    queue.init();
    await flush();
    env.view.querySelector('#btnQueueDismissFailed').click();
    await flush();
    assert.equal(env.page.requests.filter(function (r) { return r.type === 'DELETE'; }).length, 0);
    confirmAnswer = true;
    env.view.querySelector('#btnQueueDismissFailed').click();
    await flush();
    assert.equal(env.page.requests.filter(function (r) { return r.url === 'Zooid/Hints/Failed' && r.type === 'DELETE'; }).length, 1);
});

test('load reads the counts and the table, and an unchanged answer is not drawn again', async function () {
    queue.init();
    await flush();
    var drawn = 0;
    var render = queue.render;
    queue.render = function () { drawn++; render.call(queue); };
    env.responses.push({ Pending: 1 });
    await queue.load();
    env.responses.push({ Pending: 1 });
    await queue.load();
    assert.equal(drawn, 1);
    assert.equal(refreshed, 3);
});

test('startAutoRefresh and stopAutoRefresh start and stop the timer', function () {
    var started = 0;
    var cleared = 0;
    globalThis.setInterval = function () { started++; return started; };
    globalThis.clearInterval = function () { cleared++; };
    queue.startAutoRefresh();
    assert.equal(started, 1);
    queue.stopAutoRefresh();
    assert.equal(queue._poller, null);
    assert.equal(cleared, 1);
    queue.stopAutoRefresh();
    globalThis.setInterval = function () { return 1; };
    globalThis.clearInterval = function () {};
});

test('the queue reads nothing while the browser tab is hidden, and reads again once it shows', async function () {
    var ticks = [];
    globalThis.setInterval = function (fn, ms) { ticks.push({ fn: fn, ms: ms }); return 9; };
    var reads = function () { return env.page.requests.filter(function (r) { return r.url === 'Zooid/Hints'; }).length; };
    try {
        queue.startAutoRefresh();
        var tick = ticks.filter(function (t) { return t.ms === 8000; }).pop();
        var before = reads();
        globalThis.document.hidden = true;
        tick.fn();
        await flush();
        var hidden = reads();
        globalThis.document.hidden = false;
        tick.fn();
        await flush();
        assert.equal(hidden, before);
        assert.equal(reads(), before + 1);
    } finally {
        queue.stopAutoRefresh();
        globalThis.document.hidden = false;
        globalThis.setInterval = function () { return 1; };
    }
});
