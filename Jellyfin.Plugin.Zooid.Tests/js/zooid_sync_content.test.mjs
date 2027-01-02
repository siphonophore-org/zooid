// zooid_sync_content.test.mjs
// Tests for zooid_sync_content.js: the status words and classes of a content row, which filters show for the
// approval settings, and the bulk and modal actions that ask before they delete.

import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { createSyncContext, loadScript, flush, statusText } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};

var DETAIL_IDS = ['modalTitle', 'modalErrorSection', 'modalError', 'modalFacts', 'modalPaths', 'modalCompanionFilesSection', 'modalCompanionFiles'];
var IDS = ['healthFacts', 'statusGroupPending', 'pendingCount', 'deletingCount', 'statusGroupDeleting'];

var env;
var module;
var questions;
var answer;

// build
// Creates the Content view's module over a view with the elements its filters toggle.
async function build() {
    questions = [];
    answer = true;
    env = await createSyncContext(IDS, {
        confirmDialog: function (message, opts) { questions.push({ message: message, opts: opts }); return Promise.resolve(answer); },
        createDialogItem: function (opts) { return opts; }
    });
    var mod = await loadScript('zooid_sync_content.js');
    module = mod.createContentSyncTableModule(env.ctx, env.kit);
    module.table = {
        selected: [],
        items: [],
        getSelectedIds: function () { return this.selected; },
        getItems: function () { return this.items; },
        clearSelection: function () {},
        reload: function () { return Promise.resolve(); },
        refresh: function () {},
        filterOptions: {},
        setFilterOptionVisible: function (id, visible) { this.filterOptions[id] = visible; }
    };
}

beforeEach(build);

test('getDisplayStatus says Synced for a synced copy and Linked for a synced link', function () {
    assert.equal(module.getDisplayStatus({ Status: 'Synced', StorageMode: 'Copy' }), 'Synced');
    assert.equal(module.getDisplayStatus({ Status: 'Synced', StorageMode: 'Link' }), 'Linked');
    assert.equal(module.getDisplayStatus({ Status: 'Synced', StorageMode: 'Link', Cached: true }), 'Linked (cached)');
    assert.equal(module.getDisplayStatus({ Status: 'Synced', StorageMode: 'Promoting' }), 'Linked (copy next)');
});

test('getDisplayStatus adds the storage change to a row that is not synced yet', function () {
    assert.equal(module.getDisplayStatus({ Status: 'Queued', StorageMode: 'Link' }), 'Queued (Link)');
    assert.equal(module.getDisplayStatus({ Status: 'Queued', StorageMode: 'Link', Cached: true }), 'Queued (Link, cached)');
    assert.equal(module.getDisplayStatus({ Status: 'Queued', StorageMode: 'Promoting' }), 'Queued (Link to Copy)');
    assert.equal(module.getDisplayStatus({ Status: 'Errored', StorageMode: 'Unkeeping' }), 'Errored (Copy to Link)');
    assert.equal(module.getDisplayStatus({ Status: 'Ignored', StorageMode: 'Copy' }), 'Ignored');
});

test('getDisplayStatus names the kind of pending row', function () {
    assert.equal(module.getDisplayStatus({ Status: 'Pending', PendingType: 'Deletion', StorageMode: 'Copy' }), 'Pending deletion');
    assert.equal(module.getDisplayStatus({ Status: 'Pending', PendingType: 'Download', StorageMode: 'Link' }), 'Pending download (Link)');
});

test('getStatusClass gives the badge state a status maps to', function () {
    assert.equal(module.getStatusClass({ Status: 'Synced' }), 'Synced');
    assert.equal(module.getStatusClass({ Status: 'Pending' }), 'Pending');
    assert.equal(module.getStatusClass({ Status: 'Pending', PendingType: 'Replacement' }), 'Pending-Replacement');
});

test('updatePendingFilterVisibility shows the approval states only while their setting needs approval', function () {
    module.updatePendingFilterVisibility({ DownloadNewContentMode: 'RequireApproval', ReplaceExistingContentMode: 'Enabled', MissingContentAction: 'Keep' });
    assert.deepEqual(module.table.filterOptions, { optPendingDownload: true, optPendingReplacement: false, optPendingDeletion: false, optDeleting: false });
});

test('updatePendingFilterVisibility shows the deletion states whenever Removed files deletes', function () {
    ['Delete', 'DeleteAfterApproval'].forEach(function (action) {
        module.updatePendingFilterVisibility({ MissingContentAction: action });
        assert.equal(module.table.filterOptions.optPendingDeletion, true, action);
        assert.equal(module.table.filterOptions.optDeleting, true, action);
        assert.equal(env.view.querySelector('#statusGroupDeleting').classList.contains('stolon-hidden'), false, action);
    });
    module.updatePendingFilterVisibility({ MissingContentAction: 'Ignore' });
    assert.equal(module.table.filterOptions.optPendingDeletion, false);
    assert.equal(env.view.querySelector('#statusGroupDeleting').classList.contains('stolon-hidden'), true);
});

test('the pending filters read Pending replacement and Pending deletion', async function () {
    var options = [];
    var fresh = await createSyncContext([], {
        createPaginatedTable: function (view, shared, opts) { options = opts.filters.options; return { getBulkActionsContainer: function () { return null; } }; }
    });
    var mod = await loadScript('zooid_sync_content.js');
    var content = mod.createContentSyncTableModule(fresh.ctx, fresh.kit);
    content.init({});
    var labels = options.map(function (o) { return o.label; });
    assert.ok(labels.includes('Pending replacement'));
    assert.ok(labels.includes('Pending deletion'));
    assert.equal(labels.includes('Pending Replace'), false);
});

test('the filter turns each choice into the query the server reads', async function () {
    var filters = null;
    var fresh = await createSyncContext([], {
        createPaginatedTable: function (view, shared, opts) { filters = opts.filters; return { getBulkActionsContainer: function () { return null; } }; }
    });
    var mod = await loadScript('zooid_sync_content.js');
    mod.createContentSyncTableModule(fresh.ctx, fresh.kit).init({});
    assert.deepEqual(filters.buildParams('Cached'), { cached: true });
    assert.deepEqual(filters.buildParams('Synced'), { status: 'Synced', storage: 'Copy' });
    assert.deepEqual(filters.buildParams('Linked'), { status: 'Synced', storage: 'Link' });
    assert.deepEqual(filters.buildParams('Pending:Replacement'), { status: 'Pending', pendingType: 'Replacement' });
    assert.deepEqual(filters.buildParams('Queued'), { status: 'Queued' });
});

test('bulkQueue leaves out rows that are pending deletion', async function () {
    module.table.selected = ['a', 'b'];
    module.table.items = [{ SourceItemId: 'a', Status: 'Pending', PendingType: 'Deletion' }, { SourceItemId: 'b', Status: 'Queued' }];
    module.bulkQueue();
    await flush();
    var post = env.page.requests.find(function (r) { return r.url === 'Zooid/Sync/Content/Items/Queue'; });
    assert.deepEqual(JSON.parse(post.data), { SourceItemIds: ['b'] });
    assert.equal(statusText(env.view.querySelector('#syncStatus')), '1 item queued.');
});

test('bulkQueue says so when every selected row is pending deletion', async function () {
    module.table.selected = ['a'];
    module.table.items = [{ SourceItemId: 'a', Status: 'Pending', PendingType: 'Deletion' }];
    module.bulkQueue();
    await flush();
    assert.equal(env.page.requests.filter(function (r) { return r.type === 'POST'; }).length, 0);
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'No items to queue. Items pending deletion cannot be queued.');
});

test('bulkDelete asks a destructive question first and deletes only when it is confirmed', async function () {
    module.table.selected = ['a', 'b'];
    answer = false;
    module.bulkDelete();
    await flush();
    assert.equal(questions.length, 1);
    assert.equal(questions[0].message, 'The files go from this server. This cannot be undone.');
    assert.equal(questions[0].opts.title, 'Delete 2 items');
    assert.equal(questions[0].opts.confirmText, 'Delete');
    assert.equal(questions[0].opts.destructive, true);
    assert.equal(env.page.requests.filter(function (r) { return r.type === 'POST'; }).length, 0);
    answer = true;
    env.responses.push({ Deleted: 2 });
    module.bulkDelete();
    await flush();
    var post = env.page.requests.find(function (r) { return r.url === 'Zooid/Sync/Content/Items/Delete'; });
    assert.deepEqual(JSON.parse(post.data), { SourceItemIds: ['a', 'b'] });
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'Deleted 2 items.');
});

test('bulkDelete with nothing selected asks nothing', async function () {
    module.bulkDelete();
    await flush();
    assert.equal(questions.length, 0);
});

test('modalDelete shows the file as the context and deletes only when it is confirmed', async function () {
    module._sidecar = { isOpen: function () { return false; }, close: function () {} };
    module.currentModalItem = { SourceItemId: 'x', LocalPath: '/local/Film.mkv', SourcePath: '/source/Film.mkv' };
    answer = false;
    module.modalDelete();
    await flush();
    assert.equal(questions[0].message, 'It goes from this server. This cannot be undone.');
    assert.equal(questions[0].opts.title, 'Delete file');
    assert.equal(questions[0].opts.context.title, 'Film.mkv');
    assert.equal(env.page.requests.filter(function (r) { return r.type === 'POST'; }).length, 0);
    answer = true;
    module.modalDelete();
    await flush();
    assert.equal(env.page.requests.filter(function (r) { return r.url === 'Zooid/Sync/Content/Items/Delete'; }).length, 1);
    assert.equal(statusText(env.view.querySelector('#syncStatus')), 'Item deleted.');
});

test('keepMessage says how many links were moved from the cache and how many will be copied', function () {
    assert.equal(module.keepMessage({ Promoted: 2, FromCache: 0 }), '2 links will be copied on the next sync.');
    assert.equal(module.keepMessage({ Promoted: 3, FromCache: 1 }), '1 cached link is being moved into the library now, and 2 will be downloaded.');
    assert.equal(module.keepMessage({ Promoted: 2, FromCache: 2, Skipped: 1 }), '2 cached links are being moved into the library now, 1 item was not a link.');
});

test('bulkMarkSynced says how many items were marked and how many files were missing', async function () {
    module.table.selected = ['a', 'b', 'c'];
    env.responses.push({ Synced: 2, NotFound: 1 });
    module.bulkMarkSynced();
    await flush();
    assert.equal(statusText(env.view.querySelector('#syncStatus')), '2 items marked as synced, 1 local file not found.');
});

test('the controller initializes the table once and loads its rows', async function () {
    var mod = await loadScript('zooid_sync_content.js');
    var calls = [];
    var fake = {
        init: function () { calls.push('init'); },
        loadAll: function () { calls.push('loadAll'); },
        updatePendingFilterVisibility: function () { calls.push('visibility'); }
    };
    mod.createContentPageController(env.ctx, fake).init();
    await flush();
    assert.deepEqual(calls.slice(0, 1), ['init']);
    assert.ok(calls.includes('loadAll'));
    assert.ok(calls.includes('visibility'));
});

test('Pending counts everything waiting to download, be replaced, or be deleted, with each kind in its title', async function () {
    env.responses.push({ PendingDownload: 2, PendingReplacement: 1, PendingDeletion: 3, Deleting: 0 });
    await module.loadStatus();
    await flush();

    assert.equal(env.view.querySelector('#pendingCount').textContent, '6');
    assert.match(env.view.querySelector('#statusGroupPending').getAttribute('title'), /download: 2, replacement: 1, deletion: 3/);
});

test('the details of a converted copy show its format and both sizes, and a waiting row says so', async function () {
    var opened = 0;
    DETAIL_IDS.forEach(function (id) { env.view.appendChild(env.page.dom.el('div', { id: id })); });
    ['btnModalQueue', 'btnModalMarkSynced', 'btnModalDelete', 'btnModalKeep'].forEach(function (id) { env.view.appendChild(env.page.dom.el('button', { id: id }, [env.page.dom.el('span', {})])); });
    module._sidecar = { open: function () { opened++; } };
    var row = { SourceItemId: 'a', Status: 'Synced', SourcePath: '/a/film.mkv', LocalPath: '/b/film.mp4', SourceSize: 4294967296, ConvertedSize: 1073741824, ConversionFormat: 'HEVC, AAC, MP4', CompanionFiles: 'film.srt, film.ass' };
    module.table.items = [row];
    module.showItemDetail('a');
    var text = function (id) { return env.view.querySelector('#' + id).textContent; };
    assert.match(text('modalFacts'), /HEVC, AAC, MP4/);
    assert.match(text('modalPaths'), /4 GB.*1 GB/);
    module.table.items = [Object.assign({}, row, { Status: 'Queued', RetryCount: 2 })];
    module.showItemDetail('a');
    assert.doesNotMatch(text('modalFacts'), /HEVC/);
    assert.match(text('modalFacts'), /2 attempts/);
    assert.match(text('modalPaths'), /The file will be synced to this location/);
    assert.equal(opened, 2);
});
