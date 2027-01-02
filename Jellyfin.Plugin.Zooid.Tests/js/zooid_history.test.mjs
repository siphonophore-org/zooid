// zooid_history.test.mjs
// Tests for zooid_history.js: the counts and problems it shows, the rows it reads, and the sync it starts.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { installPage, loadScript, settle } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};
globalThis.setInterval = function () { return 1; };

var DIVS = ['historyStatus', 'historyProblems', 'historyTable', 'historySyncedCount', 'historyWatchedCount', 'historyInProgressCount', 'historyErroredCount', 'historyFacts'];
var STATUS = { Synced: 9, Watched: 7, InProgress: 1, Errored: 1, LastSyncTime: null, Days: [], Matches: [
    { ServerId: 's', ServerName: 'Den', SourceUserName: 'Ana', UserName: 'ana', Problem: null },
    { ServerId: 's', ServerName: 'Den', SourceUserName: 'Ben', UserName: 'ben', Problem: 'That user is not offered.' }
] };

// openPage
// Loads the History controller over its elements, answers its routes, and shows the page.
async function openPage() {
    var page = installPage({ config: { Servers: [{ HistoryMatches: [{ SourceUserId: 'x', LocalUserId: 'u1' }] }] } });
    var view = page.dom.el('div', {}, DIVS.map(function (id) { return page.dom.el('div', { id: id }); }).concat(['btnRefreshHistory', 'btnSyncHistory'].map(function (id) {
        return page.dom.el('button', { id: id }, [page.dom.el('span')]);
    })));
    page.dom.document.documentElement.appendChild(view);
    globalThis.ApiClient.getUsers = function () { return Promise.resolve([{ Id: 'u1', Name: 'ana' }, { Id: 'u2', Name: 'not matched' }]); };
    globalThis.ApiClient.fetch = function (options) {
        page.requests.push(options);
        if (options.url.indexOf('Zooid/Sync/History/Status') === 0) return Promise.resolve(STATUS);
        if (options.url.indexOf('Zooid/Sync/History/Items') === 0) {
            return Promise.resolve({ Items: [{ ItemId: 'i', Name: 'Film', UserName: 'ana', SourceUserName: 'Ana', ServerName: 'Den', Played: true, PlayCount: 1, PositionTicks: 0, LastPlayed: null, Favorite: null }], TotalCount: 1 });
        }
        return Promise.resolve({});
    };
    var mod = await loadScript('zooid_history.js');
    mod.default(view);
    view.dispatch('viewshow');
    await settle(30);
    return { page: page, view: view };
}

test('the cards show the counts, and only a match that failed gets a note', async function () {
    var opened = await openPage();
    var text = function (id) { return opened.view.querySelector('#' + id).textContent; };
    assert.deepEqual(['historySyncedCount', 'historyWatchedCount', 'historyInProgressCount', 'historyErroredCount'].map(text), ['9', '7', '1', '1']);
    assert.match(text('historyFacts'), /Never/);
    assert.match(text('historyFacts'), /Matched users2/);
    assert.equal(text('historyProblems'), 'Ben on Den: That user is not offered.');
});

test('the table reads its rows, and its filter names only matched users', async function () {
    var opened = await openPage();
    assert.equal(opened.view.querySelectorAll('#historyTable .stolon-table-row').length, 1);
    assert.equal(opened.view.querySelector('#historyTable').textContent.indexOf('not matched'), -1);
});

test('Sync runs the history task', async function () {
    var opened = await openPage();
    opened.view.querySelector('#btnSyncHistory').click();
    await settle();
    assert.ok(opened.page.requests.some(function (r) { return r.type === 'POST' && r.url === 'Zooid/Config/Tasks/ZooidHistory/Run'; }));
});
