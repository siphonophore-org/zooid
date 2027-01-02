// zooid_sync_people.test.mjs
// Tests for zooid_sync_people.js: how a person's field is written as plain text, and the comparison the detail
// sidecar draws.

import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { createSyncContext, loadScript, flush } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};

var env;
var module;

beforeEach(async function () {
    env = await createSyncContext(['peopleSyncModalTitle', 'peopleSyncModalErrorSection', 'peopleSyncModalError', 'peopleSyncModalFacts', 'peopleSyncModalChangesSummary', 'peopleSyncModalCompare', 'peopleHealthFacts']);
    var mod = await loadScript('zooid_sync_people.js');
    module = mod.createPeopleSyncTableModule(env.ctx, env.kit);
});

// values
// The values of the compared rows, by row key.
function values(entries) {
    var out = {};
    entries.forEach(function (e) { if (e.values) out[e.key] = e.values; });
    return out;
}

test('valueText writes plain text, a date as its day, a list in name order, Yes and No, and nothing for none', function () {
    assert.equal(module.valueText('Tom & Jerry <3', {}), 'Tom & Jerry <3');
    assert.equal(module.valueText('1970-01-02T00:00:00Z', { isDate: true }), '1970-01-02');
    assert.equal(module.valueText('not a date', { isDate: true }), 'not a date');
    assert.equal(module.valueText(['b', 'a'], {}), 'a, b');
    assert.equal(module.valueText(true, {}), 'Yes');
    assert.equal(module.valueText(null, {}), '');
});

test('compareEntries has the fields, tags, and provider ids, then the images, with a note on each change', function () {
    var entries = module.compareEntries({
        SourceMetadataValue: JSON.stringify({ Name: 'Ann', Tags: ['b', 'a'], ProviderIds: { Tmdb: '1' } }),
        LocalMetadataValue: JSON.stringify({ Name: 'Ann B', Tags: ['a', 'b'] }),
        SourceImagesValue: JSON.stringify({ Primary: [{ Size: 2048 }] }),
        HasMetadataChanges: true,
        MetadataChangesDetail: 'Name',
        HasImagesChanges: true,
        ImagesChangesDetail: 'Primary'
    });
    assert.deepEqual(entries.filter(function (e) { return e.section; }).map(function (e) { return e.section; }), ['Metadata', 'Images']);
    var rows = values(entries);
    assert.deepEqual(rows['field-Name'], { source: 'Ann', local: 'Ann B', after: 'Ann' });
    assert.equal(rows['field-Tags'].source, rows['field-Tags'].local);
    assert.deepEqual(rows['provider-Tmdb'], { source: '1', local: '', after: '1' });
    assert.deepEqual(rows['image-Primary'], { source: '2 KB', local: '', after: '2 KB' });
    assert.equal(entries.filter(function (e) { return e.note; }).length, 2);
});

test('compareEntries says when neither side has images', function () {
    var entries = module.compareEntries({});
    var after = entries.slice(entries.findIndex(function (e) { return e.section === 'Images'; }) + 1);
    assert.equal(after.length, 1);
    assert.ok(after[0].note);
});

test('the details show the status in its color and when the person was edited', async function () {
    var opened = 0;
    module._sidecar = { open: function () { opened++; } };
    env.responses.push({ Id: 1, PersonName: 'Ann', Status: 'Synced' });
    env.responses.push({ Timestamp: new Date().toISOString(), IsThisServer: true });
    module.showPersonDetail({ Id: 1 });
    await flush();
    assert.equal(opened, 1);
    var facts = env.view.querySelector('#peopleSyncModalFacts');
    assert.ok(facts.querySelector('.stolon-table-status-badge').classList.contains('stolon-Synced'));
    assert.match(facts.textContent, /Just now here/);
});

test('the facts under the counts show how many people are tracked', async function () {
    env.responses.push({ PersonCount: 12 });
    await module.loadHealthStats();
    assert.match(env.view.querySelector('#peopleHealthFacts').textContent, /12/);
});
