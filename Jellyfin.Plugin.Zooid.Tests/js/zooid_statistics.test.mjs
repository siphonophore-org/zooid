// zooid_statistics.test.mjs
// Tests for zooid_statistics.js: one section for each sync type that is on, a pool space pie for each server, the link
// streams chart under Content only, what shows when nothing is on or the read fails, and the chart data builders.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { installPage, loadScript, settle, strings } from './support.mjs';

// The strings handle the chart builders name their series with, in US English.
var t = { tr: function (key) { return strings[key] || key; } };

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};
globalThis.setInterval = function () { return 1; };

var IDS = ['statisticsStatus', 'statisticsIntro', 'statisticsDisabled', 'statisticsSections'];

// openPage
// Loads the Statistics controller over a view that holds the elements it uses, answers the Statistics route, and shows the page.
async function openPage(opts) {
    opts = opts || {};
    var calls = [];
    var page = installPage({ calls: calls, config: {}, storage: opts.storage });
    var view = page.dom.el('div', {}, IDS.map(function (id) { return page.dom.el('div', { id: id }); }));
    page.dom.document.documentElement.appendChild(view);
    globalThis.ApiClient.fetch = function (options) {
        page.requests.push(options);
        if (String(options.url).indexOf('PoolCache/Space') >= 0) {
            return opts.spaceFails ? Promise.reject(new Error('refused')) : Promise.resolve({ Items: opts.space || [], TotalCount: (opts.space || []).length });
        }
        if (String(options.url).indexOf('Statistics') < 0) return Promise.resolve({});
        return opts.fail ? Promise.reject(new Error('refused')) : Promise.resolve(opts.statistics || { Types: [] });
    };
    var mod = await loadScript('zooid_statistics.js');
    mod.default(view);
    view.dispatch('viewshow');
    await settle();
    return { page: page, view: view, calls: calls, mod: mod };
}

function run(added, updated, removed, at) {
    return { FinishedAt: at || '2026-04-01T08:00:00Z', Added: added, Updated: updated, Removed: removed };
}

function titles(view) {
    return Array.from(view.querySelectorAll('.stolon-collapsible-title')).map(function (el) { return el.textContent; });
}

test('each sync type the route answers with gets its own section, in order, with the Metadata heading for Metadata', async function () {
    var opened = await openPage({ statistics: { Types: [{ Key: 'Content', Runs: [run(1, 2, 3)] }, { Key: 'Metadata', Runs: [] }, { Key: 'People', Runs: [] }] } });
    assert.deepEqual(titles(opened.view), ['Content', 'Metadata', 'People']);
    assert.equal(opened.view.querySelectorAll('.stolon-bar-chart').length, 3);
    assert.equal(opened.view.querySelector('#statisticsDisabled').classList.contains('stolon-hidden'), true);
    assert.equal(opened.view.querySelector('#statisticsIntro').classList.contains('stolon-hidden'), false);
});

test('a sync type with no scan yet says so in place of its chart', async function () {
    var opened = await openPage({ statistics: { Types: [{ Key: 'People', Runs: [] }] } });
    assert.match(opened.view.querySelector('#statisticsSections').textContent, /No scan has finished yet\./);
});

test('the link streams chart shows under Content when content sync is on, and only when the route lists link streams', async function () {
    var days = { Days: ['2026-04-01', '2026-04-02'], Servers: [{ Key: 'den', Name: 'Den', Streams: [2, 0] }, { Key: 'attic', Name: 'Attic', Streams: [0, 1] }] };
    var withLinks = await openPage({ statistics: { Types: [{ Key: 'Content', Runs: [run(1, 0, 0)] }, { Key: 'People', Runs: [] }], LinkStreams: days } });
    assert.equal(withLinks.view.querySelectorAll('.stolon-line-chart').length, 1);
    assert.deepEqual(Array.from(withLinks.view.querySelectorAll('.stolon-subsection-title')).map(function (el) { return el.textContent; }), ['Link streams']);
    assert.match(withLinks.view.querySelector('.stolon-line-chart').textContent, /Den/);
    assert.match(withLinks.view.querySelector('.stolon-line-chart').textContent, /Attic/);
    var without = await openPage({ statistics: { Types: [{ Key: 'Content', Runs: [run(1, 0, 0)] }], LinkStreams: null } });
    assert.equal(without.view.querySelectorAll('.stolon-line-chart').length, 0);
});

test('a server with content sync off shows the link streams in a section of their own', async function () {
    var days = { Days: ['2026-04-01'], Servers: [{ Key: 'den', Name: 'Den', Streams: [3] }] };
    var other = await openPage({ statistics: { Types: [{ Key: 'People', Runs: [] }], LinkStreams: days } });
    assert.deepEqual(titles(other.view), ['People', 'Link streams']);
    assert.equal(other.view.querySelectorAll('.stolon-line-chart').length, 1);
    assert.equal(other.view.querySelectorAll('.stolon-subsection-title').length, 0);
    var alone = await openPage({ statistics: { Types: [], LinkStreams: days } });
    assert.deepEqual(titles(alone.view), ['Link streams']);
    assert.equal(alone.view.querySelector('#statisticsDisabled').classList.contains('stolon-hidden'), true);
    assert.equal(alone.view.querySelector('#statisticsIntro').classList.contains('stolon-hidden'), true);
    assert.equal(other.view.querySelector('#statisticsIntro').classList.contains('stolon-hidden'), false);
});

test('the page says every sync type is off when the route lists none', async function () {
    var opened = await openPage({ statistics: { Types: [] } });
    assert.equal(opened.view.querySelector('#statisticsDisabled').classList.contains('stolon-hidden'), false);
    assert.equal(opened.view.querySelector('#statisticsIntro').classList.contains('stolon-hidden'), true);
    assert.equal(opened.view.querySelectorAll('.stolon-collapsible-section').length, 0);
});

test('a read that fails says so on the page status and draws nothing', async function () {
    var opened = await openPage({ fail: true });
    assert.equal(opened.view.querySelector('#statisticsStatus').textContent, 'The statistics could not be loaded.');
    assert.equal(opened.view.querySelector('#statisticsIntro').classList.contains('stolon-hidden'), true);
    assert.equal(opened.view.querySelectorAll('.stolon-collapsible-section').length, 0);
});

test('showing the page again redraws it once, and hiding it clears the charts', async function () {
    var opened = await openPage({ statistics: { Types: [{ Key: 'Content', Runs: [run(1, 0, 0)] }] } });
    opened.view.dispatch('viewshow');
    await settle();
    assert.equal(opened.view.querySelectorAll('.stolon-bar-chart').length, 1);
    opened.view.dispatch('viewhide');
    assert.equal(opened.view.querySelectorAll('.stolon-bar-chart').length, 0);
});

test('scanChartData makes one label for each scan and the New, Updated, and Removed series', async function () {
    var mod = (await openPage()).mod;
    var data = mod.scanChartData([run(1, 2, 3), run(4, 0, 0)], t);
    assert.equal(data.labels.length, 2);
    assert.deepEqual(data.series.map(function (s) { return [s.name, s.values]; }), [['New', [1, 4]], ['Updated', [2, 0]], ['Removed', [3, 0]]]);
    assert.deepEqual(mod.scanChartData(null, t).labels, []);
});

test('streamChartData makes one line for each server, with a point for every day', async function () {
    var mod = (await openPage()).mod;
    var data = mod.streamChartData({ Days: ['2026-04-01', '2026-04-02'], Servers: [{ Key: 'den', Name: 'Den', Streams: [5] }, { Key: 'attic', Streams: [0, 3] }] }, t);
    assert.equal(data.labels.length, 2);
    assert.deepEqual(data.series.map(function (s) { return [s.name, s.values]; }), [['Den', [5, 0]], ['attic', [0, 3]]]);
    assert.deepEqual(mod.streamChartData(null, t), { labels: [], series: [] });
});

test('runLabel writes the time for a scan today and the day for an older one', async function () {
    var mod = (await openPage()).mod;
    var now = new Date(2026, 3, 2, 12, 0, 0);
    var today = mod.runLabel(new Date(2026, 3, 2, 9, 5, 0).toISOString(), now);
    var older = mod.runLabel(new Date(2026, 3, 1, 9, 5, 0).toISOString(), now);
    assert.match(today, /9.05|09.05/);
    assert.doesNotMatch(older, /:/);
    assert.match(older, /1/);
    assert.equal(mod.runLabel('not a time', now), '');
});

test('dayLabel reads the day without shifting it by a time zone, and leaves an unreadable day as it is', async function () {
    var mod = (await openPage()).mod;
    assert.equal(mod.dayLabel('2026-04-01'), new Date(2026, 3, 1).toLocaleDateString(undefined, { month: 'short', day: 'numeric' }));
    assert.equal(mod.dayLabel('soon'), 'soon');
    assert.equal(mod.dayLabel(null), '');
});

test('countAxisMax keeps a small chart on whole numbers and lets a large one choose', async function () {
    var mod = (await openPage()).mod;
    assert.equal(mod.countAxisMax([{ values: [0, 1, 2] }]), 4);
    assert.equal(mod.countAxisMax([]), 4);
    assert.equal(mod.countAxisMax([{ values: [3] }, { values: [12] }]), undefined);
});

test('usageSlices totals copies, links, and cached links over every server', async function () {
    var mod = await loadScript('zooid_statistics.js');
    var t = { tr: function (key) { return key; } };
    var slices = mod.usageSlices([{ Copies: 4, Links: 1, CachedLinks: 0 }, { Copies: 2, Links: 0, CachedLinks: 3 }], t);
    assert.deepEqual(slices, [{ label: 'ChartCopies', value: 6, color: 'blue' }, { label: 'ChartLinks', value: 1, color: 'green' }, { label: 'ChartCachedLinks', value: 3, color: 'orange' }]);
});

test('usageByServer lists the servers that have the kind, largest first, by name', async function () {
    var mod = await loadScript('zooid_statistics.js');
    var files = [{ ServerKey: 'b', Name: 'Beta', Copies: 2 }, { ServerKey: 'c', Name: 'Gamma', Copies: 4 }, { ServerKey: 'a', Name: 'Alpha', Copies: 0 }, { ServerKey: 'x', Copies: 1 }];
    assert.deepEqual(mod.usageByServer(files, 'Copies'), [{ label: 'Gamma', value: 4 }, { label: 'Beta', value: 2 }, { label: 'x', value: 1 }]);
});

var HOME = { ServerId: 'me', Name: 'Home', IsThisServer: true, IsDepot: false, HasPool: true, UsedBytes: 1073741824, PoolBytes: 4294967296 };
var LOFT = { ServerId: 'd', Name: 'Loft', IsThisServer: false, IsDepot: true, HasPool: true, UsedBytes: 0, PoolBytes: 1073741824 };
var DEN = { ServerId: 'den', Name: 'Den', IsThisServer: false, IsDepot: false, HasPool: false, UsedBytes: 0, PoolBytes: 0 };

test('the Space section draws one pie per server, in order, with its badges and a note for a server with no pool cache', async function () {
    var opened = await openPage({ statistics: { Types: [{ Key: 'People', Runs: [] }] }, space: [HOME, LOFT, DEN] });
    assert.deepEqual(titles(opened.view), ['Space', 'People']);
    var panels = Array.from(opened.view.querySelectorAll('.zooid-space-panel'));
    assert.deepEqual(panels.map(function (p) { return p.querySelector('.zooid-space-name').textContent; }), ['Home', 'Loft', 'Den']);
    assert.match(panels[0].querySelector('.zooid-space-head').textContent, /This server/);
    assert.match(panels[1].querySelector('.zooid-space-head').textContent, /Depot/);
    assert.equal(opened.view.querySelectorAll('.stolon-pie-chart').length, 3);
    assert.match(panels[0].textContent, /25%/);
    assert.match(panels[2].textContent, /No pool cache/);
});

test('the Space section stays away while no server has a pool cache or the space read fails', async function () {
    var none = await openPage({ statistics: { Types: [{ Key: 'People', Runs: [] }] }, space: [DEN] });
    assert.deepEqual(titles(none.view), ['People']);
    var failed = await openPage({ statistics: { Types: [{ Key: 'People', Runs: [] }] }, spaceFails: true });
    assert.deepEqual(titles(failed.view), ['People']);
    assert.equal(failed.view.querySelector('#statisticsStatus').textContent, '');
});

test('spaceSlices splits a pool into Used and Free, and gives nothing without a pool cache', async function () {
    var mod = await loadScript('zooid_statistics.js');
    assert.deepEqual(mod.spaceSlices(HOME, t), [
        { label: 'Used', value: 1073741824, color: 'blue' },
        { label: 'Free', value: 3221225472, color: 'gray' }
    ]);
    assert.deepEqual(mod.spaceSlices({ HasPool: true, UsedBytes: 9, PoolBytes: 4 }, t)[1].value, 0);
    assert.deepEqual(mod.spaceSlices(DEN, t), []);
    assert.deepEqual(mod.spaceSlices(null, t), []);
});

test('spacePercent gives the whole percent used, capped at 100, and nothing without a pool cache', async function () {
    var mod = await loadScript('zooid_statistics.js');
    assert.equal(mod.spacePercent(HOME), '25%');
    assert.equal(mod.spacePercent({ HasPool: true, UsedBytes: 9, PoolBytes: 4 }), '100%');
    assert.equal(mod.spacePercent({ HasPool: true, UsedBytes: 0, PoolBytes: 0 }), '');
    assert.equal(mod.spacePercent(DEN), '');
});
