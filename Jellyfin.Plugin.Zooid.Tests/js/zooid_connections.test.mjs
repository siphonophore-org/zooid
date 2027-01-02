// zooid_connections.test.mjs
// Tests for zooid_connections.js: the count cards and the table of every server, making and using a join code, answering
// what waits, trying a started join again, editing and saving a connection, cutting, blocking and unblocking, and the
// helpers behind them.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { installPage, loadScript, settle, statusText } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};
globalThis.setInterval = function () { return 1; };

var DEN_ID = 'aaaabbbbccccddddeeeeffffgggghhhh';
var LOFT_ID = 'iiiijjjjkkkkllllmmmmnnnnoooopppp';
var ATTIC_ID = 'qqqqrrrrssssttttuuuuvvvvwwwwxxxx';

// config
// A config with two connections, Den first with one library mapping.
function config() {
    return {
        Role: 'Server',
        OwnUrls: ['https://home.example.com'],
        PlaysAsUserId: '',
        ManagerServerId: '',
        Servers: [
            {
                Key: 'den', Name: 'Den', Url: 'https://den.example.com', Mode: 'Pull', IsEnabled: true,
                Identity: { ServerId: DEN_ID, Accepted: true, Role: 'Server' },
                AlternativeUrls: [], AddressLock: [], ReaderRating: 'Medium', OfferedLibraryIds: [],
                SyncContent: true, SyncMetadata: true, SyncPeople: true,
                LibraryMappings: [{ SourceLibraryId: 'their1', SourceLibraryName: 'Movies', SourceRootPath: '/srv/movies', LocalLibraryId: 'lib1', LocalLibraryName: 'Films', LocalRootPath: '/media/films', IsEnabled: true, StorageMode: 'Link', FilterMode: 'Whitelist', FilteredItems: [{ ItemId: 'x' }] }]
            },
            {
                Key: 'loft', Name: 'Loft', Url: 'https://loft.example.com', Mode: 'Sync', IsEnabled: true,
                Identity: { ServerId: LOFT_ID, Accepted: true, Role: 'Depot' }, LibraryMappings: []
            }
        ]
    };
}

// overview
// What the Connections route answers for the config above, with the given waiting rows and blocked IDs.
function overview(pending, blocked) {
    return {
        ServerId: 'zzzz', Fingerprint: 'ZZZZ-YYYY-XXXX',
        Connections: [
            { ServerId: DEN_ID, Fingerprint: 'AAAA-BBBB-CCCC', Name: 'Den', Role: 'Server', Url: 'https://den.example.com', Direction: 'Pull', Enabled: true, IsManager: false, LastCallerAddress: '203.0.113.7', LastCalledUnix: 1800000000, LastCallRefused: true },
            { ServerId: LOFT_ID, Fingerprint: 'IIII-JJJJ-KKKK', Name: 'Loft', Role: 'Depot', Url: 'https://loft.example.com', Direction: 'Sync', Enabled: true, IsManager: false }
        ],
        Pending: pending || [],
        Codes: [{ CodeId: 'c1', ExpiresUnix: 1900000000, AcceptOnUse: true, Used: false }],
        Outgoing: [{ ServerId: ATTIC_ID, Fingerprint: 'MMMM-NNNN-OOOO', Url: 'https://attic.example.com', LastAnswer: 'Waiting for the other server\'s admin to accept.', LastAskedUnix: 1800000000, ExpiresUnix: 1900000000 }],
        Blocked: blocked || []
    };
}

// rowsOf
// What the Rows route answers for an overview: connections in rank order, then what waits, started joins, and blocked servers.
function rowsOf(o) {
    var rows = [];
    o.Connections.forEach(function (c, i) {
        rows.push({ Id: 'connection:' + c.ServerId, State: c.Enabled ? 'Connected' : 'Off', ServerId: c.ServerId, Fingerprint: c.Fingerprint, Name: c.Name, Role: c.Role, Url: c.Url, Direction: c.Direction, Rank: i + 1, IsManager: c.IsManager });
    });
    o.Pending.forEach(function (p) {
        rows.push({ Id: 'waiting:' + p.Kind + ':' + p.ServerId, State: p.Ignored ? 'Ignored' : 'Waiting', ServerId: p.ServerId, Fingerprint: p.Fingerprint, Name: p.Name, PendingKind: p.Kind, IntroducerName: p.IntroducerName, IntroducerId: p.IntroducerId, AtUnix: p.ArrivedUnix });
    });
    o.Outgoing.forEach(function (j) {
        rows.push({ Id: 'joining:' + j.ServerId, State: 'Joining', ServerId: j.ServerId, Fingerprint: j.Fingerprint, Name: j.Url, Url: j.Url, LastAnswer: j.LastAnswer, ExpiresUnix: j.ExpiresUnix });
    });
    o.Blocked.forEach(function (id) { rows.push({ Id: 'blocked:' + id, State: 'Blocked', ServerId: id, Fingerprint: id.slice(0, 4).toUpperCase(), Name: id.slice(0, 4).toUpperCase() }); });
    return { Items: rows, TotalCount: rows.length };
}

// openPage
// Loads the Connections controller over a view that holds its sections, answers its requests from routes, and shows it.
//
// Inputs
// opts [object]: pending and blocked fill the overview, and routes answers a request by its url and type first.
//
// Output
// [Promise]: The page, the view, the saved configs, and the stored config.
async function openPage(opts) {
    opts = opts || {};
    var stored = config();
    if (opts.edit) opts.edit(stored);
    var page = installPage({});
    var view = page.dom.el('div', {}, [
        page.dom.el('div', { id: 'connectionsStatus' }),
        page.dom.el('div', { id: 'connectionsNoUrl', class: 'stolon-hidden' }),
        page.dom.el('div', { id: 'connectionsCards' }),
        page.dom.el('button', { id: 'btnUseCode' }),
        page.dom.el('button', { id: 'btnMakeJoinCode' }),
        page.dom.el('div', { id: 'connectionsTable' })
    ]);
    page.dom.document.documentElement.appendChild(view);
    var saves = [];
    var answered = { Items: [] };
    globalThis.ApiClient.getPluginConfiguration = function () { return Promise.resolve(JSON.parse(JSON.stringify(stored))); };
    globalThis.ApiClient.updatePluginConfiguration = function (id, next) { stored = JSON.parse(JSON.stringify(next)); saves.push(stored); return Promise.resolve(); };
    globalThis.ApiClient.fetch = function (options) {
        page.requests.push(options);
        var own = (opts.routes || {})[options.type + ' ' + options.url];
        if (own !== undefined) return Promise.resolve(typeof own === 'function' ? own(options) : own);
        if (options.url === 'Zooid/Connections') return Promise.resolve(overview(opts.pending, opts.blocked));
        if (options.url.indexOf('Zooid/Connections/Rows') === 0) {
            answered = rowsOf(overview(opts.pending, opts.blocked));
            return Promise.resolve(answered);
        }
        if (options.url === 'Library/VirtualFolders') return Promise.resolve([{ ItemId: 'lib1', Name: 'Films', Locations: ['/media/films'] }, { ItemId: 'lib2', Name: 'Shows', Locations: ['/media/shows', '/media/shows2'] }]);
        if (options.url === 'Users') return Promise.resolve([{ Id: 'u1', Name: 'Ana' }]);
        if (options.url === 'Zooid/Config/SourceLibraries') return Promise.resolve([{ Id: 'their1', Name: 'Movies', Locations: ['/srv/movies'] }, { Id: 'their2', Name: 'Series', Locations: ['/srv/series'] }]);
        return Promise.resolve({ Status: 200, Message: 'Done.' });
    };
    var mod = await loadScript('zooid_connections.js');
    mod.default(view);
    view.dispatch('viewshow');
    await settle();
    return { page: page, view: view, saves: saves, stored: function () { return stored; }, rows: function () { return answered.Items; } };
}

// row
// Finds a row of the table by text in the row the Rows route answered for it, since the test page draws no cell text.
function row(opened, text) {
    var items = opened.rows();
    var index = items.findIndex(function (item) { return JSON.stringify(item).indexOf(text) >= 0; });
    return opened.view.querySelectorAll('#connectionsTable .stolon-table-row')[index];
}

// openRow
// Clicks a row of the table and returns the sidecar it opens.
async function openRow(opened, text) {
    row(opened, text).click();
    await settle(30);
    return lastSidecar(opened);
}

// lastSidecar
// Finds the sidecar opened last.
function lastSidecar(opened) {
    var all = opened.page.dom.document.querySelectorAll('.stolon-sidecar');
    return all[all.length - 1] || null;
}

// button
// Finds a button by its text, leaving out its icon, or by its label, within a root.
function button(root, text) {
    return Array.from(root.querySelectorAll('button')).find(function (b) {
        var icon = b.querySelector('.material-icons');
        var words = b.textContent.slice(icon ? icon.textContent.length : 0).trim();
        return words === text || b.getAttribute('aria-label') === text;
    });
}

// field
// Finds the input of a field by its label within a root.
function field(root, label) {
    var box = Array.from(root.querySelectorAll('label')).find(function (l) { return l.textContent === label; });
    var container = box ? (box.closest('.inputContainer') || box.closest('.checkboxContainer') || box.parentNode) : null;
    return container ? container.querySelector('input, select') : null;
}

// hiddenUp
// Whether an element or any element around it is hidden.
function hiddenUp(el) {
    for (var at = el; at; at = at.parentNode) {
        if (at.classList && at.classList.contains('stolon-hidden')) return true;
        if (at.style && at.style.display === 'none') return true;
        if (at.hidden === true) return true;
    }
    return false;
}

// type
// Sets an input's value and raises its input and change events.
function type(input, value) {
    if (input.type === 'checkbox') input.checked = value;
    else input.value = value;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
}

// sent
// Lists the requests of one method made to routes that start with a path.
function sent(opened, method, path) {
    return opened.page.requests.filter(function (r) { return r.type === method && r.url.indexOf(path) === 0; });
}

// confirmLast
// Clicks a button of the dialog opened last, which sits over any sidecar.
function confirmLast(dom, text) {
    var dialogs = Array.from(dom.document.querySelectorAll('.stolon-dialog')).filter(function (d) { return !d.classList.contains('stolon-sidecar'); });
    var target = dialogs[dialogs.length - 1];
    var found = target ? button(target, text) : null;
    if (found) found.click();
    return !!found;
}

// openEditor
// Opens a connection's editor from its row in the table.
async function openEditor(opened, name) {
    return openRow(opened, name);
}

test('the cards count every kind, and the table lists connections in rank order, then what waits, started joins, and blocked servers', async function () {
    var opened = await openPage({ pending: [{ Kind: 'Join', ServerId: ATTIC_ID, Fingerprint: 'QQQQ-RRRR-SSSS', Name: 'Attic', IntroducerName: '', IntroducerId: '', ArrivedUnix: 1800000000, Ignored: false }], blocked: ['zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz'] });
    var cards = Array.from(opened.view.querySelectorAll('#connectionsCards .stolon-card')).map(function (c) { return c.textContent; });
    assert.deepEqual(cards, ['2Connections', '1Waiting', '1Joining', '1Codes', '1Blocked']);
    cards.forEach(function (c) { assert.equal(c.replace(/^[0-9]+/, '').indexOf(' '), -1, 'each card label is one word: ' + c); });
    assert.equal(opened.view.querySelectorAll('#connectionsTable .stolon-table-row').length, 5);
    assert.deepEqual(opened.rows().map(function (r) { return r.State; }), ['Connected', 'Connected', 'Waiting', 'Joining', 'Blocked']);
    assert.match(opened.view.querySelector('#connectionsTable').textContent, /5 items/);
    assert.equal(opened.view.querySelector('#connectionsNoUrl').classList.contains('stolon-hidden'), true);
});

test('the page reads the cards and the table again every 15 seconds while no sidecar is open', async function () {
    var ticks = [];
    var before = globalThis.setInterval;
    globalThis.setInterval = function (fn, ms) { ticks.push({ fn: fn, ms: ms }); return 7; };
    try {
        var opened = await openPage();
        var reads = function () { return sent(opened, 'GET', 'Zooid/Connections/Rows').length; };
        var tick = ticks.filter(function (t) { return t.ms === 15000; }).pop();
        assert.ok(tick, 'a 15 second timer runs');
        var first = reads();
        tick.fn();
        await settle(30);
        assert.equal(reads(), first + 1);
        opened.view.querySelector('#btnUseCode').click();
        await settle(30);
        tick.fn();
        await settle(30);
        assert.equal(reads(), first + 1, 'an open sidecar holds the refresh');
    } finally {
        globalThis.setInterval = before;
    }
});

test('the page reads nothing again while the browser tab is hidden', async function () {
    var ticks = [];
    var before = globalThis.setInterval;
    globalThis.setInterval = function (fn, ms) { ticks.push({ fn: fn, ms: ms }); return 7; };
    try {
        var opened = await openPage();
        var reads = function () { return sent(opened, 'GET', 'Zooid/Connections/Rows').length; };
        var tick = ticks.filter(function (t) { return t.ms === 15000; }).pop();
        var first = reads();
        globalThis.document.hidden = true;
        tick.fn();
        await settle(30);
        assert.equal(reads(), first);
    } finally {
        globalThis.document.hidden = false;
        globalThis.setInterval = before;
    }
});

test('a server with no address of its own shows the warning to add one under Settings', async function () {
    var opened = await openPage({ edit: function (c) { c.OwnUrls = []; } });
    assert.equal(opened.view.querySelector('#connectionsNoUrl').classList.contains('stolon-hidden'), false);
});

test('making a join code posts its address and accept on use, shows the code to copy, and withdraws an open code', async function () {
    var opened = await openPage({ routes: { 'POST Zooid/Connections/Codes': { Status: 200, Message: 'CODE-123' } } });
    opened.view.querySelector('#btnMakeJoinCode').click();
    await settle(30);
    var side = lastSidecar(opened);
    type(field(side, 'Server URL'), 'https://other.example.com');
    type(field(side, 'Accept on use'), false);
    button(side, 'Make join code').click();
    await settle(30);
    var posted = sent(opened, 'POST', 'Zooid/Connections/Codes');
    assert.equal(posted.length, 1);
    assert.deepEqual(JSON.parse(posted[0].data), { Url: 'https://other.example.com', AcceptOnUse: false });
    assert.ok(Array.from(side.querySelectorAll('input, textarea')).some(function (i) { return i.value === 'CODE-123'; }));
    assert.ok(lastSidecar(opened), 'the sidecar stays open to copy the code');
    button(side, 'Withdraw').click();
    await settle(30);
    assert.equal(sent(opened, 'DELETE', 'Zooid/Connections/Codes/c1').length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Join code withdrawn.');
});

test('a join code this server cannot make shows the reason in the sidecar', async function () {
    var opened = await openPage({ routes: { 'POST Zooid/Connections/Codes': { Status: 400, Message: 'Set this server\'s address under Settings first.' } } });
    opened.view.querySelector('#btnMakeJoinCode').click();
    await settle(30);
    var side = lastSidecar(opened);
    button(side, 'Make join code').click();
    await settle(30);
    assert.match(side.textContent, /Set this server's address/);
    assert.ok(!Array.from(side.querySelectorAll('input, textarea')).some(function (i) { return i.value === 'CODE-123'; }));
});

test('using a code asks for one first, then posts it with the private network choice and reports the answer', async function () {
    var opened = await openPage({ routes: { 'POST Zooid/Connections/Join': { Status: 200, Message: 'Connected to Attic.' } } });
    opened.view.querySelector('#btnUseCode').click();
    await settle(30);
    var side = lastSidecar(opened);
    button(side, 'Join').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Join').length, 0);
    assert.match(side.textContent, /Enter the join code\./);
    type(field(side, 'Join code'), '  PASTED  ');
    type(field(side, 'Allow private network address'), true);
    button(side, 'Join').click();
    await settle(30);
    var posted = sent(opened, 'POST', 'Zooid/Connections/Join');
    assert.deepEqual(JSON.parse(posted[0].data), { Code: 'PASTED', AllowPrivateNetwork: true });
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Connected to Attic.');
});

test('a waiting join opens to accept, reject, or ignore it, and an introduction ask is accepted with its introducer', async function () {
    var opened = await openPage({ pending: [
        { Kind: 'Join', ServerId: ATTIC_ID, Fingerprint: 'QQQQ-RRRR-SSSS', Name: 'Attic', IntroducerName: '', IntroducerId: '', ArrivedUnix: 1800000000, Ignored: false },
        { Kind: 'IntroduceAsk', ServerId: 'qqqq', Fingerprint: '', Name: 'Shed', IntroducerName: 'Den', IntroducerId: DEN_ID, ArrivedUnix: 1800000000, Ignored: true }
    ], routes: { ['POST Zooid/Connections/Pending/Join/' + ATTIC_ID + '/Accept']: { Status: 200, Message: 'Accepted.' } } });
    var side = await openRow(opened, 'Attic');
    assert.match(side.textContent, /QQQQ-RRRR-SSSS/);
    button(side, 'Accept').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/Join/' + ATTIC_ID + '/Accept').length, 1);

    side = await openRow(opened, 'Shed');
    assert.match(side.textContent, /Den/);
    button(side, 'Show again').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/IntroduceAsk/qqqq/Ignore?ignored=false').length, 1);
    side = await openRow(opened, 'Shed');
    button(side, 'Accept').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/IntroduceAsk/qqqq/Accept?introducerId=' + DEN_ID).length, 1);
    side = await openRow(opened, 'Attic');
    button(side, 'Reject').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/Join/' + ATTIC_ID + '/Reject').length, 1);
});

test('a started join opens with its last answer, and can be tried again or withdrawn', async function () {
    var opened = await openPage({ routes: { ['POST Zooid/Connections/Outgoing/' + ATTIC_ID + '/Retry']: { Status: 202, Message: 'Waiting for the other server\'s admin to accept.' } } });
    var side = await openRow(opened, 'attic.example.com');
    assert.match(side.textContent, /Waiting for the other server's admin to accept\./);
    button(side, 'Try again').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Outgoing/' + ATTIC_ID + '/Retry').length, 1);
    button(side, 'Withdraw').click();
    await settle(30);
    assert.equal(sent(opened, 'DELETE', 'Zooid/Connections/Outgoing/' + ATTIC_ID).length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Join withdrawn.');
});

test('blocking a connection asks first and blocks its server, and a blocked row unblocks after asking', async function () {
    var opened = await openPage({ blocked: [ATTIC_ID] });
    var editor = await openEditor(opened, 'Loft');
    button(editor, 'Block').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Block'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + LOFT_ID + '/Block?blocked=true').length, 1);
    row(opened, 'blocked:').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Unblock'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + ATTIC_ID + '/Block?blocked=false').length, 1);
});

test('a Pull connection hides linking, and on a holder shows Limits with the link only fields hidden', async function () {
    var plain = await openPage();
    var den = await openEditor(plain, 'Den');
    assert.equal(field(den, 'Link streams at once').closest('.stolon-collapsible-section').classList.contains('stolon-hidden'), true);

    var opened = await openPage({ edit: function (c) { c.PoolSharePercent = 50; c.LinkCacheSizing = 'All'; } });
    var editor = await openEditor(opened, 'Den');
    var streams = field(editor, 'Link streams at once');
    assert.equal(streams.closest('.stolon-collapsible-section').classList.contains('stolon-hidden'), false);
    assert.equal(hiddenUp(streams), false);
    assert.equal(hiddenUp(field(editor, 'Honor remote bitrate limits')), true);
    assert.match(editor.textContent, /pool files this server sends that server/);
    type(streams, '2');
    button(editor, 'Save').click();
    await settle(30);
    var saved = opened.saves[opened.saves.length - 1].Servers.find(function (s) { return s.Key === 'den'; });
    assert.equal(saved.LinkMaxStreams, 2);
});

test('Allow linking shows Honor remote bitrate limits and Limits while it is on, and hides them while it is off', async function () {
    var opened = await openPage();
    var loft = await openEditor(opened, 'Loft');
    var allow = field(loft, 'Allow linking');
    var honor = field(loft, 'Honor remote bitrate limits');
    var streams = field(loft, 'Link streams at once');
    assert.equal(allow.checked, false);
    assert.equal(hiddenUp(honor), true);
    assert.equal(hiddenUp(streams), true);
    type(allow, true);
    assert.equal(hiddenUp(honor), false);
    assert.equal(hiddenUp(streams), false);
    type(allow, false);
    assert.equal(hiddenUp(honor), true);
    assert.equal(hiddenUp(streams), true);
});

test('editing a connection saves its settings and its library mappings, leaving the Storage page fields alone', async function () {
    var opened = await openPage();
    var editor = await openEditor(opened, 'Den');
    assert.ok(editor, 'the editor opens');
    type(field(editor, 'Name'), 'Basement');
    type(field(editor, 'Reader rating'), 'High');
    type(field(editor, 'Rank'), '2');
    type(field(editor, 'Version rule'), 'Smallest');
    type(field(editor, 'Versions per title'), '2');
    button(editor, 'Save').click();
    await settle(30);
    var saved = opened.saves[opened.saves.length - 1];
    assert.deepEqual(saved.Servers.map(function (s) { return s.Key; }), ['loft', 'den']);
    var den = saved.Servers[1];
    assert.equal(den.Name, 'Basement');
    assert.equal(den.ReaderRating, 'High');
    assert.equal(den.Mode, 'Pull');
    assert.equal(den.Identity.ServerId, DEN_ID);
    assert.equal(den.LibraryMappings.length, 1);
    var mapping = den.LibraryMappings[0];
    assert.equal(mapping.SourceLibraryName, 'Movies');
    assert.equal(mapping.LocalRootPath, '/media/films');
    assert.equal(mapping.StorageMode, 'Link');
    assert.equal(mapping.FilterMode, 'Whitelist');
    assert.deepEqual(mapping.FilteredItems, [{ ItemId: 'x' }]);
    assert.equal(mapping.VersionsPerTitle, 2);
    assert.equal(mapping.VersionRule, 'Smallest');
    assert.equal('StoredSourceLibraryId' in mapping, false);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Connection saved.');
});

test('a failed read of their libraries offers to try again, and a retry draws the mappings', async function () {
    var calls = 0;
    var opened = await openPage({
        routes: {
            'POST Zooid/Config/SourceLibraries': function () {
                calls++;
                return calls === 1 ? Promise.reject(new Error('down')) : [{ Id: 'their1', Name: 'Movies', Locations: ['/srv/movies'] }];
            }
        }
    });
    var editor = await openEditor(opened, 'Den');
    assert.match(editor.textContent, /Could not read that server's libraries/);
    assert.equal(field(editor, 'Their library'), null);
    button(editor, 'Try again').click();
    await settle(30);
    assert.equal(calls, 2);
    assert.doesNotMatch(editor.textContent, /Could not read that server's libraries/);
    assert.equal(button(editor, 'Try again'), undefined);
    assert.ok(field(editor, 'Their library'), 'the mappings are drawn');
});

test('the Enabled and Sync types switches are large checkboxes, and turning one off saves', async function () {
    var opened = await openPage();
    var editor = await openEditor(opened, 'Den');
    var tiles = Array.from(editor.querySelectorAll('.stolon-checkbox.stolon-large'));
    var names = tiles.map(function (t) { return t.querySelector('.stolon-check-label').textContent; });
    ['Enabled', 'Content', 'Metadata', 'People'].forEach(function (name) { assert.ok(names.indexOf(name) >= 0, name + ' is a large checkbox'); });
    var people = tiles[names.indexOf('People')].querySelector('input');
    people.checked = false;
    people.dispatchEvent(new Event('change', { bubbles: true }));
    button(editor, 'Save').click();
    await settle(30);
    var den = opened.saves[opened.saves.length - 1].Servers.find(function (s) { return s.Key === 'den'; });
    assert.equal(den.SyncPeople, false);
    assert.equal(den.SyncContent, true);
});

test('a connection that takes the default libraries hides its own list and saves the default, and turning it off shows the list', async function () {
    var opened = await openPage({ edit: function (c) { c.DefaultOfferedLibraryIds = ['lib2']; c.Servers.find(function (x) { return x.Key === 'den'; }).OfferDefaultLibraries = true; } });
    var editor = await openEditor(opened, 'Den');
    var tile = Array.from(editor.querySelectorAll('.stolon-checkbox.stolon-large')).find(function (t) { return /Offer the default libraries/.test(t.textContent); });
    assert.ok(tile, 'the switch shows');
    var list = Array.from(editor.querySelectorAll('.stolon-check-row')).find(function (r) { return /Shows/.test(r.textContent) && !r.classList.contains('stolon-large'); });
    assert.ok(list, 'the own list has a row for each library');
    assert.ok(list.closest('.stolon-hidden'), 'the own list is hidden');
    button(editor, 'Save').click();
    await settle(30);
    var den = opened.saves[opened.saves.length - 1].Servers.find(function (s) { return s.Key === 'den'; });
    assert.equal(den.OfferDefaultLibraries, true);
    assert.deepEqual(den.OfferedLibraryIds, ['lib2']);
    var input = tile.querySelector('input');
    input.checked = false;
    input.dispatchEvent(new Event('change', { bubbles: true }));
    assert.equal(list.closest('.stolon-hidden'), null);
});

test('a mapping card ticks every folder not left out, saves an unticked folder as left out, and ticks every folder of a library it moves to', async function () {
    var opened = await openPage({
        routes: {
            'POST Zooid/Config/SourceLibraries': [
                { Id: 'their1', Name: 'Movies', Locations: ['/srv/movies', '/srv/movies2'] },
                { Id: 'their2', Name: 'Series', Locations: ['/srv/series', '/srv/series2'] }
            ]
        }
    });
    var editor = await openEditor(opened, 'Den');
    await settle(30);
    function folderRows() {
        return Array.from(editor.querySelectorAll('.stolon-check-row')).filter(function (r) { return /^\/srv\//.test(r.textContent.trim()); });
    }
    assert.deepEqual(folderRows().map(function (r) { return [r.textContent.trim(), r.querySelector('input').checked]; }), [['/srv/movies', true], ['/srv/movies2', true]]);
    var second = folderRows()[1].querySelector('input');
    second.checked = false;
    second.dispatchEvent(new Event('change', { bubbles: true }));
    button(editor, 'Save').click();
    await settle(30);
    var mapping = opened.saves[opened.saves.length - 1].Servers.find(function (x) { return x.Key === 'den'; }).LibraryMappings[0];
    assert.deepEqual(mapping.ExcludedSourceFolders, ['/srv/movies2']);
    assert.deepEqual(mapping.SourceFolders, ['/srv/movies', '/srv/movies2']);
    assert.equal(mapping.SourceRootPath, '/srv/movies');
    var their = field(editor, 'Their library');
    type(their, 'their2');
    await settle(30);
    assert.deepEqual(folderRows().map(function (r) { return [r.textContent.trim(), r.querySelector('input').checked]; }), [['/srv/series', true], ['/srv/series2', true]]);
});

test('a mapping card shows its local folders, the main one first and then each split folder', async function () {
    var opened = await openPage({ edit: function (c) { var m = c.Servers[0].LibraryMappings[0]; m.LocalRootPath = '/media/films'; m.SplitRootPaths = ['/mnt/disk2/films']; } });
    var editor = await openEditor(opened, 'Den');
    await settle(30);
    var text = editor.textContent;
    assert.ok(text.indexOf('/media/films') >= 0 && text.indexOf('/mnt/disk2/films') > text.indexOf('/media/films'), 'both folders show, main first');
    button(editor, 'Save').click();
    await settle(30);
    var mapping = opened.saves[opened.saves.length - 1].Servers.find(function (x) { return x.Key === 'den'; }).LibraryMappings[0];
    assert.equal(mapping.LocalRootPath, '/media/films');
    assert.deepEqual(mapping.SplitRootPaths, ['/mnt/disk2/films']);
});

test('Split rule shows on a mapping card only while it has more than one local folder', async function () {
    var opened = await openPage({ edit: function (c) { var m = c.Servers[0].LibraryMappings[0]; m.LocalRootPath = '/media/films'; m.SplitRootPaths = ['/mnt/disk2/films']; } });
    var editor = await openEditor(opened, 'Den');
    await settle(30);
    var split = field(editor, 'Split rule');
    assert.ok(split, 'the card has a Split rule');
    assert.equal(hiddenUp(split), false);
    var one = await openPage();
    var plain = await openEditor(one, 'Den');
    await settle(30);
    var none = field(plain, 'Split rule');
    assert.ok(!none || hiddenUp(none), 'one local folder hides Split rule');
});

test('disconnecting asks first, then cuts the connection, and the editor says what Disconnect and Block do', async function () {
    var opened = await openPage();
    var editor = await openEditor(opened, 'Den');
    assert.match(editor.textContent, /Disconnect ends the connection on both servers/);
    assert.match(editor.textContent, /Block also refuses this server/);
    button(editor, 'Disconnect').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Cancel'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + DEN_ID + '/Disconnect').length, 0);
    button(editor, 'Disconnect').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Disconnect'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + DEN_ID + '/Disconnect').length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Disconnected from Den.');
});

test('mappingsToSave fills names and paths from the libraries, and a moved row drops its picks', async function () {
    installPage({});
    var mod = await loadScript('zooid_connections.js');
    var theirs = [{ Id: 'a', Name: 'Movies', Locations: ['/srv/a'] }, { Id: 'b', Name: 'Series', Locations: ['/srv/b'] }];
    var locals = [{ Id: 'l', Name: 'Films', Locations: ['/media/l'] }];
    var rows = mod.mappingRows([{ SourceLibraryId: 'a', SourceRootPath: '/srv/a', ExcludedSourceFolders: ['/srv/a'], LocalLibraryId: 'l', FilterMode: 'Whitelist', FilteredItems: [{ ItemId: 'x' }], PermanentItems: [{ ItemId: 'y' }], SplitRule: 'FillInOrder', VersionsPerTitle: 2 }]);
    rows[0].SourceLibraryId = 'b';
    rows[0].LocalFolders = [' /media/main ', '/media/more', ''];
    var saved = mod.mappingsToSave(rows, theirs, locals)[0];
    assert.equal(saved.SourceLibraryName, 'Series');
    assert.equal(saved.SourceRootPath, '/srv/b');
    assert.deepEqual(saved.SourceFolders, ['/srv/b']);
    assert.equal(saved.ExcludedSourceFolders, null);
    assert.equal(saved.LocalLibraryName, 'Films');
    assert.equal(saved.LocalRootPath, '/media/main');
    assert.deepEqual(saved.SplitRootPaths, ['/media/more']);
    assert.equal('LocalFolders' in saved, false);
    assert.equal(saved.SplitRule, 'FillInOrder');
    assert.equal(saved.VersionsPerTitle, 2);
    assert.deepEqual(saved.FilteredItems, []);
    assert.equal(saved.PermanentItems, null);
    assert.equal(saved.FilterMode, 'Whitelist');
});

test('mappingsToSave leaves out the unticked folders their library still has, takes a folder it adds, and defaults the local folder', async function () {
    installPage({});
    var mod = await loadScript('zooid_connections.js');
    var theirs = [{ Id: 'a', Name: 'Movies', Locations: ['/srv/a1', '/srv/a2', '/srv/a3'] }];
    var locals = [{ Id: 'l', Name: 'Films', Locations: ['/media/l'] }];
    var rows = mod.mappingRows([{ SourceLibraryId: 'a', SourceRootPath: '/srv/a2', SourceFolders: ['/srv/a1', '/srv/a2'], ExcludedSourceFolders: [' /srv/a1 ', '/srv/gone'], LocalLibraryId: 'l' }]);
    assert.deepEqual(rows[0].ExcludedSourceFolders, ['/srv/a1', '/srv/gone']);
    assert.deepEqual(rows[0].LocalFolders, []);
    var saved = mod.mappingsToSave(rows, theirs, locals)[0];
    assert.deepEqual(saved.SourceFolders, ['/srv/a1', '/srv/a2', '/srv/a3'], 'the folder their library added is known');
    assert.deepEqual(saved.ExcludedSourceFolders, ['/srv/a1'], 'a folder their library dropped is not kept');
    assert.equal(saved.SourceRootPath, '/srv/a2');
    assert.equal(saved.LocalRootPath, '/media/l');
    assert.equal(saved.SplitRootPaths, null);
    rows[0].ExcludedSourceFolders = ['/srv/a1', '/srv/a2', '/srv/a3'];
    var all = mod.mappingsToSave(rows, theirs, locals)[0];
    assert.deepEqual(all.ExcludedSourceFolders, ['/srv/a1', '/srv/a2', '/srv/a3'], 'a card with every folder unticked takes nothing');
    assert.equal(all.SourceRootPath, '');
    rows[0].ExcludedSourceFolders = ['/srv/a1'];
    var unknown = mod.mappingsToSave(rows, [], locals)[0];
    assert.deepEqual(unknown.SourceFolders, ['/srv/a1', '/srv/a2'], 'a library missing from their list keeps its saved folders');
    assert.deepEqual(unknown.ExcludedSourceFolders, ['/srv/a1']);
    assert.deepEqual(mod.mappingRows([{ SourceLibraryId: 'a', SourceRootPath: '/srv/a1' }])[0].ExcludedSourceFolders, [], 'a mapping that leaves nothing out ticks every folder');
});

test('a mapping card leaves a left out folder unticked and ticks a folder their library added after it was saved', async function () {
    var opened = await openPage({
        edit: function (c) { var m = c.Servers[0].LibraryMappings[0]; m.SourceFolders = ['/srv/movies', '/srv/old']; m.ExcludedSourceFolders = ['/srv/old']; },
        routes: { 'POST Zooid/Config/SourceLibraries': [{ Id: 'their1', Name: 'Movies', Locations: ['/srv/old', '/srv/movies', '/srv/movies-new'] }] }
    });
    var editor = await openEditor(opened, 'Den');
    await settle(30);
    var rows = Array.from(editor.querySelectorAll('.stolon-check-row')).filter(function (r) { return /^\/srv\//.test(r.textContent.trim()); });
    assert.deepEqual(rows.map(function (r) { return [r.textContent.trim(), r.querySelector('input').checked]; }), [['/srv/old', false], ['/srv/movies', true], ['/srv/movies-new', true]]);
    button(editor, 'Save').click();
    await settle(30);
    var mapping = opened.saves[opened.saves.length - 1].Servers.find(function (x) { return x.Key === 'den'; }).LibraryMappings[0];
    assert.deepEqual(mapping.SourceFolders, ['/srv/old', '/srv/movies', '/srv/movies-new']);
    assert.deepEqual(mapping.ExcludedSourceFolders, ['/srv/old']);
    assert.equal(mapping.SourceRootPath, '/srv/movies');
});

test('applyConnectionEdit moves a connection to its rank and leaves other entries in place', async function () {
    installPage({});
    var mod = await loadScript('zooid_connections.js');
    var accepted = function (key) { return { Key: key, Identity: { Accepted: true } }; };
    var cfg = { Servers: [accepted('a'), { Key: 'waiting' }, accepted('b'), accepted('c')] };
    assert.equal(mod.applyConnectionEdit(cfg, 'c', { Name: 'C' }, 1), true);
    assert.deepEqual(cfg.Servers.map(function (s) { return s.Key; }), ['c', 'a', 'waiting', 'b']);
    assert.equal(cfg.Servers[0].Name, 'C');
    mod.applyConnectionEdit(cfg, 'c', {}, 3);
    assert.deepEqual(cfg.Servers.map(function (s) { return s.Key; }), ['a', 'waiting', 'b', 'c']);
    assert.equal(mod.applyConnectionEdit(cfg, 'gone', {}, 1), false);
});

test('pendingRoute adds the introducer to an accepted request and the choice to an ignore', async function () {
    installPage({});
    var mod = await loadScript('zooid_connections.js');
    assert.equal(mod.pendingRoute({ Kind: 'Join', ServerId: 's' }, 'Reject'), 'Connections/Pending/Join/s/Reject');
    assert.equal(mod.pendingRoute({ Kind: 'IntroduceAsk', ServerId: 's', IntroducerId: 'i' }, 'Accept'), 'Connections/Pending/IntroduceAsk/s/Accept?introducerId=i');
    assert.equal(mod.pendingRoute({ Kind: 'Introduction', ServerId: 's' }, 'Ignore', false), 'Connections/Pending/Introduction/s/Ignore?ignored=false');
});

test('lockEntryValid takes an address, a range, or a host name, and refuses a URL, a port, or a typo', async function () {
    installPage({});
    var mod = await loadScript('zooid_connections.js');
    ['203.0.113.7', '203.0.113.0/24', '2001:db8::1', '2001:db8::/32', '::ffff:203.0.113.7', 'kelp.family', 'Kelp.Family.', 'nas', 'home-1.example.com'].forEach(function (entry) {
        assert.equal(mod.lockEntryValid(entry), true, entry + ' is valid');
    });
    ['', ' ', 'https://kelp.family', 'kelp.family:8096', 'kelp.family/web', '-kelp.family', 'kelp..family', '203.0.113.300', '203.0.113.0/40', '2001:db8::/129', 'a::b::c', 'kelp.family/24'].forEach(function (entry) {
        assert.equal(mod.lockEntryValid(entry), false, entry + ' is refused');
    });
});

test('the editor shows where the connection last called from and that the address lock refused it', async function () {
    var opened = await openPage();
    var den = await openEditor(opened, 'Den');
    assert.match(den.textContent, /Last called from 203\.0\.113\.7, .+\. The address lock refused it\./);
    var loft = await openEditor(opened, 'Loft');
    assert.doesNotMatch(loft.textContent, /Last called from/);
});

// withHistory
// Turns history sync on, with Ana offered to Den and one of Den's users matched with Ana.
function withHistory(stored) {
    stored.EnableHistorySync = true;
    stored.Servers[0].Mode = 'Sync';
    stored.Servers[0].HistoryUserIds = ['u1'];
    stored.Servers[0].HistoryMatches = [{ SourceUserId: 't1', SourceUserName: 'Tess', LocalUserId: 'u1' }];
}

// match
// Finds the picker beside one of their users.
function match(side, name) {
    return Array.from(side.querySelectorAll('.stolon-mapping-table select')).find(function (select) { return select.getAttribute('aria-label').indexOf(name) >= 0; }) || null;
}

test('History lists the users Den offers, and saves who is offered and matched', async function () {
    var routes = {};
    routes['GET Zooid/Sync/History/Users/' + DEN_ID] = [{ Id: 't1', Name: 'Tess' }, { Id: 't2', Name: 'Tom' }];
    var opened = await openPage({ edit: withHistory, routes: routes });
    var side = await openEditor(opened, 'Den');
    assert.equal(match(side, 'Tess').value, 'u1');
    assert.equal(match(side, 'Tom').value, '');
    type(match(side, 'Tess'), '');
    type(match(side, 'Tom'), 'u1');
    button(side, 'Save').click();
    await settle(30);
    assert.deepEqual(opened.stored().Servers[0].HistoryUserIds, ['u1']);
    assert.deepEqual(opened.stored().Servers[0].HistoryMatches, [{ SourceUserId: 't2', SourceUserName: 'Tom', LocalUserId: 'u1' }]);
});

test('History keeps the matches when Den does not answer, and lets one no longer offered be cleared', async function () {
    var routes = {};
    routes['GET Zooid/Sync/History/Users/' + DEN_ID] = function () { return Promise.reject(new Error('down')); };
    var opened = await openPage({ edit: withHistory, routes: routes });
    var side = await openEditor(opened, 'Den');
    type(field(side, 'Name'), 'Den two');
    button(side, 'Save').click();
    await settle(30);
    assert.equal(opened.stored().Servers[0].Name, 'Den two');
    assert.equal(opened.stored().Servers[0].HistoryMatches.length, 1);

    routes['GET Zooid/Sync/History/Users/' + DEN_ID] = [];
    opened = await openPage({ edit: withHistory, routes: routes });
    side = await openEditor(opened, 'Den');
    type(match(side, 'Tess'), '');
    button(side, 'Save').click();
    await settle(30);
    assert.deepEqual(opened.stored().Servers[0].HistoryMatches, []);
});

test('History offers a user here to one row only, and asks nobody while history sync is off', async function () {
    var routes = {};
    routes['GET Zooid/Sync/History/Users/' + DEN_ID] = [{ Id: 't1', Name: 'Tess' }, { Id: 't2', Name: 'Tom' }];
    var opened = await openPage({ edit: withHistory, routes: routes });
    var side = await openEditor(opened, 'Den');
    var taken = function (name) { return Array.from(match(side, name).querySelectorAll('option')).find(function (o) { return o.value === 'u1'; }).disabled; };
    assert.deepEqual([taken('Tess'), taken('Tom')], [false, true]);
    type(match(side, 'Tess'), '');
    assert.equal(taken('Tom'), false);

    opened = await openPage({ routes: routes });
    side = await openEditor(opened, 'Den');
    assert.equal(match(side, 'Tess'), null);
    assert.equal(sent(opened, 'GET', 'Zooid/Sync/History').length, 0);
    assert.equal(historyFields(side).hasAttribute('inert'), true);
    assert.match(side.textContent, /Turn on Enable history sync under Settings/);
});

// historyFields
// Finds what the History section grays out.
function historyFields(side) {
    var title = Array.from(side.querySelectorAll('h3')).filter(function (h) { return h.textContent === 'Offered users'; })[0];
    return title.parentNode;
}

// pickDirection
// Chooses a Direction as a click on its card does.
function pickDirection(side, value) {
    var group = side.querySelector('.stolon-choice-group');
    Array.from(group.querySelectorAll('input')).forEach(function (input) { input.checked = input.value === value; });
    group.dispatchEvent(new Event('change'));
}

test('History is grayed out until Direction is Sync, and keeps who was chosen', async function () {
    var routes = {};
    routes['GET Zooid/Sync/History/Users/' + DEN_ID] = [{ Id: 't1', Name: 'Tess' }];
    var opened = await openPage({ edit: function (stored) { withHistory(stored); stored.Servers[0].Mode = 'Pull'; }, routes: routes });
    var side = await openEditor(opened, 'Den');
    var fields = historyFields(side);
    assert.equal(fields.hasAttribute('inert'), true);
    assert.equal(fields.classList.contains('zooid-inactive'), true);
    assert.match(side.textContent, /Set Direction to Sync to use history/);
    button(side, 'Save').click();
    await settle(30);
    assert.deepEqual(opened.stored().Servers[0].HistoryUserIds, ['u1']);
    assert.equal(opened.stored().Servers[0].HistoryMatches.length, 1);

    side = await openEditor(opened, 'Den');
    pickDirection(side, 'Sync');
    fields = historyFields(side);
    assert.equal(fields.hasAttribute('inert'), false);
    assert.equal(fields.classList.contains('zooid-inactive'), false);
    assert.doesNotMatch(side.textContent, /Set Direction to Sync to use history/);
});
