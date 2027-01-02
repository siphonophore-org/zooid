// zooid_sync_metadata.test.mjs
// Tests for zooid_sync_metadata.js: how a metadata value is written, the comparison the detail sidecar draws, and the
// change badges it shows for the categories that are on.

import { test, beforeEach } from 'node:test';
import assert from 'node:assert/strict';
import { createSyncContext, loadScript, flush } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};

var env;
var module;

beforeEach(async function () {
    env = await createSyncContext(['metadataSyncModalChangesSummary', 'metadataSyncModalCompare', 'metadataSyncModalTitle', 'metadataSyncModalErrorSection', 'metadataSyncModalError', 'metadataSyncModalFacts', 'metadataSyncModalPaths', 'metadataHealthFacts']);
    var mod = await loadScript('zooid_sync_metadata.js');
    module = mod.createMetadataSyncTableModule(env.ctx, env.kit);
    module.currentConfig = {};
});

// values
// The values of the compared rows, by row key.
function values(entries) {
    var out = {};
    entries.forEach(function (e) { if (e.values) out[e.key] = e.values; });
    return out;
}

test('valueText writes Yes and No for a flag, a list in name order, a date as its day, plain text, and nothing for none', function () {
    assert.equal(module.valueText(true, { isBoolean: true }), 'Yes');
    assert.equal(module.valueText(false, { isBoolean: true }), 'No');
    assert.equal(module.valueText(null, { isBoolean: true }), '');
    assert.equal(module.valueText('', {}), '');
    assert.equal(module.valueText(['b', 'a'], { isArray: true }), 'a, b');
    assert.equal(module.valueText('2020-05-06T10:00:00Z', { isDate: true }), '2020-05-06');
    assert.equal(module.valueText('Tom & Jerry <3', {}), 'Tom & Jerry <3');
});

test('listRows gives the count and the names in name order, so the same items in another order match', function () {
    var rows = values(module.listRows('tags', ['b', 'a'], ['a', 'b', 'c']));
    assert.deepEqual(rows['tags-count'], { source: '2', local: '3', after: '2' });
    assert.deepEqual(rows['tags-items'], { source: 'a, b', local: 'a, b, c', after: 'a, b' });
    var same = values(module.listRows('tags', ['b', 'a'], ['a', 'b']));
    assert.equal(same['tags-items'].source, same['tags-items'].local);
    assert.deepEqual(values(module.listRows('tags', null, undefined))['tags-count'], { source: '0', local: '0', after: '0' });
});

test('coreRows lists the fields and each provider id from either side, or one empty provider row', function () {
    var rows = values(module.coreRows({ Name: 'A', ProviderIds: { Tmdb: '1' } }, { Name: 'B', ProviderIds: { Imdb: 'tt2' } }));
    assert.deepEqual(rows['field-Name'], { source: 'A', local: 'B', after: 'A' });
    assert.deepEqual(rows['provider-Imdb'], { source: '', local: 'tt2', after: '' });
    assert.deepEqual(rows['provider-Tmdb'], { source: '1', local: '', after: '1' });
    assert.ok(values(module.coreRows({}, {})).providers);
});

test('imageRows lists every image type from either side, and a note when there are none', function () {
    var rows = values(module.imageRows({ Primary: [{ Size: 2048 }] }, { Backdrop: [{ Size: 1024 }, { Size: 1024 }] }));
    assert.deepEqual(rows['image-Primary'], { source: '2 KB', local: '', after: '2 KB' });
    assert.deepEqual(rows['image-Backdrop'], { source: '', local: '2 KB (2)', after: '' });
    assert.equal(module.imageRows(null, null).length, 1);
    assert.match(module.imageRows(null, null)[0].note, /image/i);
});

test('segmentRows lists each segment type with its times, keeps what is here without a source, and a note when there are none', function () {
    var source = { Segments: [{ Type: 'Intro', StartTicks: 50000000, EndTicks: 650000000 }, { Type: 'Outro', StartTicks: 36000000000, EndTicks: 36600000000 }] };
    var local = { Segments: [{ Type: 'Intro', StartTicks: 50000000, EndTicks: 650000000 }] };
    var rows = values(module.segmentRows(source, local));
    assert.equal(rows['segment-Intro'].source, '0:05 to 1:05');
    assert.equal(rows['segment-Intro'].local, '0:05 to 1:05');
    assert.deepEqual(rows['segment-Outro'], { source: '1:00:00 to 1:01:00', local: '', after: '1:00:00 to 1:01:00' });
    assert.equal(values(module.segmentRows(null, local))['segment-Intro'].after, '0:05 to 1:05');
    assert.match(module.segmentRows(null, null)[0].note, /No media segments/);
});

test('compareEntries has a section for each category that is on, with the note on why it changed', function () {
    module.currentConfig = { MetadataSyncGenres: false, MetadataSyncTags: false, MetadataSyncStudios: false, MetadataSyncImages: false };
    var entries = module.compareEntries({ SourceMetadataValue: '{"Name":"A"}', LocalMetadataValue: '{"Name":"B"}', HasMetadataChanges: true, MetadataChangesDetail: 'Name' });
    assert.deepEqual(entries.filter(function (e) { return e.section; }).map(function (e) { return e.section; }), ['Metadata']);
    assert.ok(entries.some(function (e) { return e.note && /Name/.test(e.note); }));
    module.currentConfig = { MetadataSyncMetadata: false, MetadataSyncGenres: false, MetadataSyncTags: false, MetadataSyncStudios: false, MetadataSyncImages: false };
    assert.deepEqual(module.compareEntries({}), []);
});

test('drawCompare draws the comparison with the server names over their columns, in place of the last one', function () {
    var holder = env.view.querySelector('#metadataSyncModalCompare');
    env.kit.drawCompare(holder, module.listRows('tags', ['a'], ['b']), 'Den', 'Home');
    env.kit.drawCompare(holder, module.listRows('tags', ['a'], ['b']), 'Loft', 'Home');
    assert.equal(holder.children.length, 1);
    assert.match(holder.textContent, /Loft/);
    assert.match(holder.textContent, /Home/);
    assert.match(holder.textContent, /After sync/);
    assert.doesNotMatch(holder.textContent, /Den/);
});

test('buildChangesSummary gives one badge for each category that is on, orange when it changed', function () {
    module.currentConfig = { MetadataSyncPeople: true };
    module.buildChangesSummary({ HasMetadataChanges: true, HasImagesChanges: false, HasPeopleChanges: false, HasStudiosChanges: true,
        SourceMetadataValue: JSON.stringify({ Genres: ['A'], Tags: ['t'] }), LocalMetadataValue: JSON.stringify({ Genres: ['B'], Tags: ['t'] }) });
    var html = env.view.querySelector('#metadataSyncModalChangesSummary').innerHTML;
    assert.match(html, /<span class="stolon-badge stolon-orange">Metadata: Changes<\/span>/);
    assert.match(html, /<span class="stolon-badge stolon-orange">Genres: Changes<\/span>/);
    assert.match(html, /<span class="stolon-badge stolon-green">Tags: Synced<\/span>/);
    assert.match(html, /<span class="stolon-badge stolon-green">Images: Synced<\/span>/);
    assert.match(html, /<span class="stolon-badge stolon-green">People: Synced<\/span>/);
    assert.match(html, /<span class="stolon-badge stolon-orange">Studios: Changes<\/span>/);
});

test('buildChangesSummary leaves out the categories that are turned off', function () {
    module.currentConfig = { MetadataSyncMetadata: false, MetadataSyncGenres: false, MetadataSyncTags: false, MetadataSyncStudios: false, MetadataSyncImages: false };
    module.buildChangesSummary({});
    assert.equal(env.view.querySelector('#metadataSyncModalChangesSummary').innerHTML, '');
});

test('the details show the status in its color, the route, when it was edited, and both files', async function () {
    var opened = 0;
    module._sidecar = { open: function () { opened++; } };
    env.responses.push({ Id: 1, ItemName: 'Film', Status: 'Queued', SourceLibraryName: 'Movies', LocalLibraryName: 'Films', SourcePath: '/a/film.mkv', LocalPath: '/b/film.mkv' });
    env.responses.push({ Timestamp: new Date().toISOString(), IsThisServer: true });
    module.showItemDetail(1);
    await flush();
    assert.equal(opened, 1);
    var facts = env.view.querySelector('#metadataSyncModalFacts');
    assert.ok(facts.querySelector('.stolon-table-status-badge').classList.contains('stolon-Queued'));
    assert.match(facts.textContent, /Movies → Films/);
    assert.match(facts.textContent, /Just now here/);
    assert.match(env.view.querySelector('#metadataSyncModalPaths').textContent, /\/a\/film\.mkv.*\/b\/film\.mkv/);
});

test('the facts under the counts show the last sync and the mapped libraries', async function () {
    env.responses.push({ LastMetadataSyncTime: null, Servers: [] });
    await module.loadHealthStats();
    assert.match(env.view.querySelector('#metadataHealthFacts').textContent, /Never/);
});
