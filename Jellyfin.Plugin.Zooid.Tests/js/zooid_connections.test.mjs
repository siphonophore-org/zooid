// zooid_connections.test.mjs
// Tests for zooid_connections.js: making and using a join code, answering what waits, editing and saving a
// connection's settings and library mappings, cutting and blocking, and the helpers behind them.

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
            { ServerId: DEN_ID, Fingerprint: 'AAAA-BBBB-CCCC', Name: 'Den', Role: 'Server', Url: 'https://den.example.com', Direction: 'Pull', Enabled: true, IsManager: false },
            { ServerId: LOFT_ID, Fingerprint: 'IIII-JJJJ-KKKK', Name: 'Loft', Role: 'Depot', Url: 'https://loft.example.com', Direction: 'Sync', Enabled: true, IsManager: false }
        ],
        Pending: pending || [],
        Codes: [{ CodeId: 'c1', ExpiresUnix: 1900000000, AcceptOnUse: true, Used: false }],
        Outgoing: [{ ServerId: ATTIC_ID, Fingerprint: 'MMMM-NNNN-OOOO', Url: 'https://attic.example.com', LastAnswer: 'Waiting for the other server\'s admin to accept.', LastAskedUnix: 1800000000, ExpiresUnix: 1900000000 }],
        Blocked: blocked || []
    };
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
    var view = page.dom.el('div', {}, [page.dom.el('div', { id: 'connectionsStatus' }), page.dom.el('div', { id: 'connectionsSections' })]);
    page.dom.document.documentElement.appendChild(view);
    var saves = [];
    globalThis.ApiClient.getPluginConfiguration = function () { return Promise.resolve(JSON.parse(JSON.stringify(stored))); };
    globalThis.ApiClient.updatePluginConfiguration = function (id, next) { stored = JSON.parse(JSON.stringify(next)); saves.push(stored); return Promise.resolve(); };
    globalThis.ApiClient.fetch = function (options) {
        page.requests.push(options);
        var own = (opts.routes || {})[options.type + ' ' + options.url];
        if (own !== undefined) return Promise.resolve(typeof own === 'function' ? own(options) : own);
        if (options.url === 'Zooid/Connections') return Promise.resolve(overview(opts.pending, opts.blocked));
        if (options.url === 'Library/VirtualFolders') return Promise.resolve([{ ItemId: 'lib1', Name: 'Films', Locations: ['/media/films'] }, { ItemId: 'lib2', Name: 'Shows', Locations: ['/media/shows', '/media/shows2'] }]);
        if (options.url === 'Users') return Promise.resolve([{ Id: 'u1', Name: 'Ana' }]);
        if (options.url === 'Zooid/GetSourceLibraries') return Promise.resolve([{ Id: 'their1', Name: 'Movies', Locations: ['/srv/movies'] }, { Id: 'their2', Name: 'Series', Locations: ['/srv/series'] }]);
        return Promise.resolve({ Status: 200, Message: 'Done.' });
    };
    var mod = await loadScript('zooid_connections.js');
    mod.default(view);
    view.dispatch('viewshow');
    await settle();
    return { page: page, view: view, saves: saves, stored: function () { return stored; } };
}

// section
// Finds a section of the page by its title.
function section(view, title) {
    var heading = Array.from(view.querySelectorAll('.stolon-collapsible-title')).find(function (el) { return el.textContent === title; });
    return heading ? heading.closest('.stolon-collapsible-section') : null;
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
// Opens a connection's editor from its row in the Connections table.
async function openEditor(opened, name) {
    var table = section(opened.view, 'Connections');
    var row = Array.from(table.querySelectorAll('.stolon-data-row')).find(function (r) { return r.textContent.indexOf(name) >= 0; });
    row.click();
    await settle(30);
    return opened.page.dom.document.querySelector('.stolon-sidecar');
}

test('making a join code posts its address and accept on use, then shows the code to copy', async function () {
    var opened = await openPage({ routes: { 'POST Zooid/Connections/Codes': { Status: 200, Message: 'CODE-123' } } });
    var codes = section(opened.view, 'Join codes');
    type(field(codes, 'Server URL'), 'https://other.example.com');
    type(field(codes, 'Accept on use'), false);
    button(codes, 'Make join code').click();
    await settle(30);
    var posted = sent(opened, 'POST', 'Zooid/Connections/Codes');
    assert.equal(posted.length, 1);
    assert.deepEqual(JSON.parse(posted[0].data), { Url: 'https://other.example.com', AcceptOnUse: false });
    assert.match(codes.textContent, /Join code made\./);
    var shown = Array.from(codes.querySelectorAll('input')).find(function (i) { return i.value === 'CODE-123'; });
    assert.ok(shown, 'the code shows to copy');
    assert.match(codes.textContent, /c1/);
});

test('a join code this server cannot make shows the reason and no code', async function () {
    var opened = await openPage({ routes: { 'POST Zooid/Connections/Codes': { Status: 400, Message: 'Set this server\'s address first.' } } });
    var codes = section(opened.view, 'Join codes');
    button(codes, 'Make join code').click();
    await settle(30);
    assert.match(codes.textContent, /Set this server's address first\./);
    assert.equal(Array.from(codes.querySelectorAll('input')).some(function (i) { return i.value === 'CODE-123'; }), false);
});

test('withdrawing an open code deletes it', async function () {
    var opened = await openPage();
    button(section(opened.view, 'Join codes'), 'Withdraw').click();
    await settle(30);
    assert.equal(sent(opened, 'DELETE', 'Zooid/Connections/Codes/c1').length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Join code withdrawn.');
});

test('a started join shows with its last answer, and can be tried again or withdrawn', async function () {
    var opened = await openPage({ routes: { ['POST Zooid/Connections/Outgoing/' + ATTIC_ID + '/Retry']: { Status: 202, Message: 'Waiting for the other server\'s admin to accept.' } } });
    var use = section(opened.view, 'Use a code');
    assert.match(use.textContent, /attic\.example\.com/);
    assert.match(use.textContent, /Waiting for the other server's admin to accept\./);
    button(use, 'Try again').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Outgoing/' + ATTIC_ID + '/Retry').length, 1);
    button(use, 'Withdraw').click();
    await settle(30);
    assert.equal(sent(opened, 'DELETE', 'Zooid/Connections/Outgoing/' + ATTIC_ID).length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Join withdrawn.');
});

test('using a code posts the pasted code and the private network choice, and reports the answer', async function () {
    var opened = await openPage({ routes: { 'POST Zooid/Connections/Join': { Status: 200, Message: 'Connected to Attic.' } } });
    var use = section(opened.view, 'Use a code');
    button(use, 'Join').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Join').length, 0);
    assert.match(use.textContent, /Enter the join code\./);
    type(field(use, 'Join code'), '  PASTED  ');
    type(field(use, 'Allow private network address'), true);
    button(use, 'Join').click();
    await settle(30);
    assert.deepEqual(JSON.parse(sent(opened, 'POST', 'Zooid/Connections/Join')[0].data), { Code: 'PASTED', AllowPrivateNetwork: true });
    assert.match(use.textContent, /Connected to Attic\./);
});

test('Waiting hides while nothing waits, and accepting a join posts to its Accept route', async function () {
    var empty = await openPage();
    assert.ok(section(empty.view, 'Waiting').classList.contains('stolon-hidden'));

    var join = { Kind: 'Join', ServerId: 'qqqq', Fingerprint: 'QQQQ-RRRR-SSSS', Name: 'Attic', IntroducerName: '', IntroducerId: '', ArrivedUnix: 1800000000, Ignored: false };
    var opened = await openPage({ pending: [join] });
    var waiting = section(opened.view, 'Waiting');
    assert.equal(waiting.classList.contains('stolon-hidden'), false);
    assert.match(waiting.textContent, /Attic/);
    button(waiting, 'Accept').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/Join/qqqq/Accept').length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Done.');
});

test('an introduction request is accepted with its introducer, and ignored rows show only when asked', async function () {
    var ask = { Kind: 'IntroduceAsk', ServerId: 'qqqq', Fingerprint: 'QQQQ', Name: 'Attic', IntroducerName: 'Den', IntroducerId: DEN_ID, ArrivedUnix: 1800000000, Ignored: false };
    var hidden = { Kind: 'Introduction', ServerId: 'rrrr', Fingerprint: 'RRRR', Name: 'Shed', IntroducerName: 'Den', IntroducerId: DEN_ID, ArrivedUnix: 1800000000, Ignored: true };
    var opened = await openPage({ pending: [ask, hidden] });
    var waiting = section(opened.view, 'Waiting');
    assert.doesNotMatch(waiting.textContent, /Shed/);
    type(field(waiting, 'Show ignored'), true);
    assert.match(waiting.textContent, /Shed/);
    button(waiting, 'Ignore').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/IntroduceAsk/qqqq/Ignore?ignored=true').length, 1);
    button(section(opened.view, 'Waiting'), 'Accept').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/Pending/IntroduceAsk/qqqq/Accept?introducerId=' + DEN_ID).length, 1);
});

test('saving This server writes its role, Server URLs, Plays as, and manager', async function () {
    var opened = await openPage();
    var server = section(opened.view, 'This server');
    assert.ok(Array.from(server.querySelectorAll('input')).some(function (i) { return i.value === 'ZZZZ-YYYY-XXXX'; }));
    type(field(server, 'Role'), 'Depot');
    type(field(server, 'Manager'), LOFT_ID);
    server.querySelector('.stolon-save-button').click();
    await settle(30);
    var saved = opened.saves[opened.saves.length - 1];
    assert.equal(saved.Role, 'Depot');
    assert.equal(saved.ManagerServerId, LOFT_ID);
    assert.deepEqual(saved.OwnUrls, ['https://home.example.com']);
});

test('a Pull connection hides linking, and on a holder shows the stream limits with a per viewer limit that saves', async function () {
    var plain = await openPage();
    var den = await openEditor(plain, 'Den');
    assert.equal(field(den, 'Link streams at once').closest('.stolon-collapsible-section').classList.contains('stolon-hidden'), true);

    var opened = await openPage({ edit: function (c) { c.PoolSharePercent = 50; c.LinkCacheSizing = 'All'; } });
    var editor = await openEditor(opened, 'Den');
    var limits = field(editor, 'Streams per viewer');
    assert.equal(limits.closest('.stolon-collapsible-section').classList.contains('stolon-hidden'), false);
    assert.equal(limits.closest('.stolon-indent').classList.contains('stolon-hidden'), false);
    assert.match(editor.textContent, /pool files it sends that server/);
    type(limits, '2');
    button(editor, 'Save').click();
    await settle(30);
    var saved = opened.saves[opened.saves.length - 1].Servers.find(function (s) { return s.Key === 'den'; });
    assert.equal(saved.LinkMaxStreamsPerViewer, 2);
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

test('cutting a connection asks first, then cuts it', async function () {
    var opened = await openPage();
    var editor = await openEditor(opened, 'Den');
    button(editor, 'Cut').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Cancel'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + DEN_ID + '/Cut').length, 0);
    button(editor, 'Cut').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Cut'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + DEN_ID + '/Cut').length, 1);
    assert.equal(statusText(opened.view.querySelector('#connectionsStatus')), 'Cut Den.');
});

test('blocking a connection asks first and blocks its server, and the block list unblocks it', async function () {
    var opened = await openPage({ blocked: [DEN_ID] });
    var editor = await openEditor(opened, 'Loft');
    button(editor, 'Block').click();
    await settle(30);
    assert.equal(confirmLast(opened.page.dom, 'Block'), true);
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + LOFT_ID + '/Block?blocked=true').length, 1);
    var blocked = section(opened.view, 'Blocked servers');
    assert.equal(blocked.classList.contains('stolon-hidden'), false);
    button(blocked, 'Unblock').click();
    await settle(30);
    assert.equal(sent(opened, 'POST', 'Zooid/Connections/' + DEN_ID + '/Block?blocked=false').length, 1);
});

test('mappingsToSave fills names and paths from the libraries, and a moved row drops its picks', async function () {
    installPage({});
    var mod = await loadScript('zooid_connections.js');
    var theirs = [{ Id: 'a', Name: 'Movies', Locations: ['/srv/a'] }, { Id: 'b', Name: 'Series', Locations: ['/srv/b'] }];
    var locals = [{ Id: 'l', Name: 'Films', Locations: ['/media/l'] }];
    var rows = mod.mappingRows([{ SourceLibraryId: 'a', SourceRootPath: '/srv/a', LocalLibraryId: 'l', FilterMode: 'Whitelist', FilteredItems: [{ ItemId: 'x' }], PermanentItems: [{ ItemId: 'y' }], SplitRule: 1, VersionsPerTitle: 2 }]);
    rows[0].SourceLibraryId = 'b';
    rows[0].SplitRootPaths = [' /media/more ', ''];
    var saved = mod.mappingsToSave(rows, theirs, locals)[0];
    assert.equal(saved.SourceLibraryName, 'Series');
    assert.equal(saved.SourceRootPath, '/srv/b');
    assert.equal(saved.LocalLibraryName, 'Films');
    assert.equal(saved.LocalRootPath, '/media/l');
    assert.deepEqual(saved.SplitRootPaths, ['/media/more']);
    assert.equal(saved.SplitRule, 'FillInOrder');
    assert.equal(saved.VersionsPerTitle, 2);
    assert.deepEqual(saved.FilteredItems, []);
    assert.equal(saved.PermanentItems, null);
    assert.equal(saved.FilterMode, 'Whitelist');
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
