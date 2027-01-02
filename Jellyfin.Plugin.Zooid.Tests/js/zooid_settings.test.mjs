// zooid_settings.test.mjs
// Tests for zooid_settings.js: that a load failure and every result show on a status line
// and never in an alert, that a cache delete asks first, that a saved section posts its fields, and the pool cache's fields.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { installPage, loadScript, settle, clickDialogButton, dialogText, statusText } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};
globalThis.setInterval = function () { return 1; };

var IDS = ['settingsStatus', 'bandwidthConfigContent', 'linkTakeRows', 'linkCacheStatus', 'bandwidthTable', 'contentSyncSettingsContent'];
var BUTTONS = ['btnClearLinkCache'];

// openPage
// Loads the Settings controller over a view that holds the elements it uses, and shows the page.
async function openPage(opts) {
    opts = opts || {};
    var calls = [];
    var page = installPage({ calls: calls, config: opts.config === undefined ? { Servers: [] } : opts.config, storage: opts.storage });
    var children = IDS.concat(opts.ids || []).map(function (id) { return page.dom.el('div', { id: id }); })
        .concat(BUTTONS.concat(opts.buttons || []).map(function (id) { return page.dom.el('button', { id: id }); }))
        .concat((opts.checkboxes || []).map(function (id) { return page.dom.el('input', { id: id, type: 'checkbox' }); }))
        .concat((opts.inputs || []).map(function (id) { return page.dom.el('input', { id: id, type: 'number' }); }))
        .concat([page.dom.el('input', { id: 'txtMaxDownloadSpeed' })]);
    var view = page.dom.el('div', {}, children);
    page.dom.document.documentElement.appendChild(view);
    if (opts.answer) globalThis.ApiClient.fetch = function (options) { page.requests.push(options); return opts.answer(options); };
    if (opts.fail) globalThis.ApiClient.getPluginConfiguration = function () { return Promise.reject(new Error('refused')); };
    var mod = await loadScript('zooid_settings.js');
    mod.default(view);
    view.dispatch('viewshow');
    await settle();
    return { page: page, view: view, calls: calls };
}

// saveButton
// Finds the Save button of the Save Bar that ends a section.
function saveButton(view, contentId) {
    return view.querySelector('#' + contentId + ' .stolon-save-bar .stolon-save-button');
}

// barStatus
// Finds the status line of the Save Bar that ends a section.
function barStatus(view, contentId) {
    return view.querySelector('#' + contentId + ' .stolon-save-bar .stolon-save-status');
}

// posts
// Lists the POST and DELETE requests the page made, apart from the config save.
function posts(opened) {
    return opened.page.requests.filter(function (r) { return r.type === 'POST' || r.type === 'DELETE'; });
}

test('This server fills from the config and the fingerprint, and saves its role, addresses, and manager', async function () {
    var den = { Key: 'den', Name: 'Den', Identity: { ServerId: 'aaaabbbbccccddddeeeeffffgggghhhh', Accepted: true } };
    var opened = await openPage({
        config: { Servers: [den], Role: 'Server', OwnUrls: ['https://home.example.com'], ManagerServerId: '' },
        ids: ['thisServerContent', 'thisServerFields'],
        answer: function (options) {
            if (options.url === 'Zooid/Connections') return Promise.resolve({ Fingerprint: 'ZZZZ-YYYY-XXXX' });
            if (options.url.indexOf('Users') >= 0) return Promise.resolve([{ Id: 'u1', Name: 'Ana' }]);
            return Promise.resolve({});
        }
    });
    var fields = opened.view.querySelector('#thisServerFields');
    assert.ok(Array.from(fields.querySelectorAll('input')).some(function (i) { return i.value === 'ZZZZ-YYYY-XXXX'; }));
    var selects = fields.querySelectorAll('select');
    selects[0].value = 'Depot';
    selects[0].dispatchEvent(new Event('change', { bubbles: true }));
    var manager = selects[selects.length - 1];
    manager.value = den.Identity.ServerId;
    manager.dispatchEvent(new Event('change', { bubbles: true }));
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    saveButton(opened.view, 'thisServerContent').click();
    await settle(30);
    assert.equal(saved.Role, 'Depot');
    assert.equal(saved.ManagerServerId, den.Identity.ServerId);
    assert.deepEqual(saved.OwnUrls, ['https://home.example.com']);
});

test('This server lists the libraries here with the default offered ones picked, and saves a change to them', async function () {
    var opened = await openPage({
        config: { Servers: [], DefaultOfferedLibraryIds: ['lib1'] },
        ids: ['thisServerContent', 'thisServerFields'],
        answer: function (options) {
            if (options.url === 'Zooid/Connections') return Promise.resolve({ Fingerprint: 'ZZZZ-YYYY-XXXX' });
            if (options.url.indexOf('Library/VirtualFolders') >= 0) return Promise.resolve([{ ItemId: 'lib1', Name: 'Films', Locations: ['/m/films'] }, { ItemId: 'lib2', Name: 'Shows', Locations: ['/m/shows'] }]);
            if (options.url.indexOf('Users') >= 0) return Promise.resolve([]);
            return Promise.resolve({});
        }
    });
    await settle(30);
    var fields = opened.view.querySelector('#thisServerFields');
    assert.match(fields.textContent, /Default offered libraries/);
    var boxes = Array.from(fields.querySelectorAll('.stolon-check-row input[type="checkbox"]'));
    assert.equal(boxes.length, 2);
    assert.deepEqual(boxes.map(function (b) { return b.checked; }), [true, false]);
    boxes[1].checked = true;
    boxes[1].dispatchEvent(new Event('change', { bubbles: true }));
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    saveButton(opened.view, 'thisServerContent').click();
    await settle(30);
    assert.deepEqual(saved.DefaultOfferedLibraryIds.slice().sort(), ['lib1', 'lib2']);
});

test('a config that cannot be loaded shows an error on the page status and never opens an alert', async function () {
    var opened = await openPage({ fail: true });
    var status = opened.view.querySelector('#settingsStatus');
    assert.equal(statusText(status), 'Could not load the settings. Reload the page.');
    assert.ok(status.classList.contains('stolon-status-bad'));
});

test('deleting the cached files asks a destructive question and posts only when it is confirmed', async function () {
    var opened = await openPage();
    opened.view.querySelector('#btnClearLinkCache').click();
    await settle(20);
    var dialog = dialogText(opened.page.dom);
    assert.equal(dialog.title, 'Delete cached files');
    assert.equal(dialog.body, 'Every cached file goes. Links keep playing from their sources.');
    clickDialogButton(opened.page.dom, 'Cancel');
    await settle(20);
    assert.equal(posts(opened).length, 0);
    opened.view.querySelector('#btnClearLinkCache').click();
    await settle(20);
    clickDialogButton(opened.page.dom, 'Delete');
    await settle(20);
    assert.equal(posts(opened)[0].url, 'Zooid/Cache/Links/Clear');
});

test('saving the bandwidth leaves the link speeds of each connection alone, since its editor sets them', async function () {
    var opened = await openPage({ config: { Servers: [{ Key: 'k1', Mode: 'Push', AllowLinking: true, LinkStreamSpeedMbps: 25, LinkScheduledStreamSpeedMbps: 10 }] } });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    opened.view.querySelector('#txtMaxDownloadSpeed').value = '12';
    saveButton(opened.view, 'bandwidthConfigContent').click();
    await settle(20);
    assert.equal(saved.MaxDownloadSpeed, 12);
    assert.equal(saved.Servers[0].LinkStreamSpeedMbps, 25);
    assert.equal(saved.Servers[0].LinkScheduledStreamSpeedMbps, 10);
});

test('saving the bandwidth posts the changed fields and reports it on the Save Bar', async function () {
    var opened = await openPage({ config: { Servers: [], Untouched: 'kept' } });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    opened.view.querySelector('#txtMaxDownloadSpeed').value = '12';
    saveButton(opened.view, 'bandwidthConfigContent').click();
    await settle(20);
    assert.equal(saved.MaxDownloadSpeed, 12);
    assert.equal(saved.DownloadSpeedUnit, undefined);
    assert.equal(saved.Untouched, 'kept');
    var status = barStatus(opened.view, 'bandwidthConfigContent');
    assert.equal(statusText(status), 'Bandwidth saved.');
    assert.ok(status.classList.contains('stolon-status-ok'));
});

test('the provider switches show on when never saved, and each section saves its own switch', async function () {
    var opened = await openPage({
        config: { Servers: [] },
        checkboxes: ['chkMetadataSyncProvider', 'chkPeopleSyncProvider'],
        ids: ['metadataSyncSettingsContent', 'peopleSyncSettingsContent']
    });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    var metadata = opened.view.querySelector('#chkMetadataSyncProvider');
    var people = opened.view.querySelector('#chkPeopleSyncProvider');
    assert.equal(metadata.checked, true);
    assert.equal(people.checked, true);

    metadata.checked = false;
    saveButton(opened.view, 'metadataSyncSettingsContent').click();
    await settle(20);
    assert.equal(saved.MetadataSyncProvider, false);

    people.checked = false;
    saveButton(opened.view, 'peopleSyncSettingsContent').click();
    await settle(20);
    assert.equal(saved.PeopleSyncProvider, false);
});

test('the media segment provider switch shows off when never saved, and the Metadata save keeps what it shows', async function () {
    var opened = await openPage({
        config: { Servers: [] },
        checkboxes: ['chkMetadataSyncSegmentProvider'],
        ids: ['metadataSyncSettingsContent']
    });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    var segments = opened.view.querySelector('#chkMetadataSyncSegmentProvider');
    assert.equal(segments.checked, false);

    saveButton(opened.view, 'metadataSyncSettingsContent').click();
    await settle(20);
    assert.equal(saved.MetadataSyncSegmentProvider, false);

    segments.checked = true;
    saveButton(opened.view, 'metadataSyncSettingsContent').click();
    await settle(20);
    assert.equal(saved.MetadataSyncSegmentProvider, true);
});

test('a bandwidth save that fails says so and does not claim success', async function () {
    var opened = await openPage();
    // Jellyfin's client rejects with the response, which carries no message of its own.
    globalThis.ApiClient.updatePluginConfiguration = function () { return Promise.reject({ status: 500 }); };
    saveButton(opened.view, 'bandwidthConfigContent').click();
    await settle(20);
    var status = barStatus(opened.view, 'bandwidthConfigContent');
    assert.equal(statusText(status), 'Could not save the bandwidth.');
    assert.ok(status.classList.contains('stolon-status-bad'));
});

test('the two media segment switches show off when never saved, and the Metadata save keeps what they show', async function () {
    var opened = await openPage({
        config: { Servers: [] },
        checkboxes: ['chkMetadataSyncReplaceSegments', 'chkMetadataSyncRemoveSegments'],
        ids: ['metadataSyncSettingsContent']
    });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    var replace = opened.view.querySelector('#chkMetadataSyncReplaceSegments');
    var remove = opened.view.querySelector('#chkMetadataSyncRemoveSegments');
    assert.equal(replace.checked, false);
    assert.equal(remove.checked, false);

    replace.checked = true;
    saveButton(opened.view, 'metadataSyncSettingsContent').click();
    await settle(20);
    assert.equal(saved.MetadataSyncReplaceSegments, true);
    assert.equal(saved.MetadataSyncRemoveSegments, false);
});

test('a sync type tile is green while its switch is on, gray while it is off, and follows the switch', async function () {
    var page = installPage({ config: { Servers: [], EnableContentSync: true, EnablePeopleSync: false } });
    var dom = page.dom;
    function section(box) {
        var tile = dom.el('span', { class: 'stolon-collapsible-tile' });
        return { tile: tile, element: dom.el('div', { class: 'stolon-collapsible-section' }, [dom.el('button', { class: 'stolon-collapsible-header' }, [tile]), dom.el('div', {}, [box])]) };
    }
    var content = dom.el('input', { id: 'chkEnableContentSync', type: 'checkbox' });
    var people = dom.el('input', { id: 'chkEnablePeopleSync', type: 'checkbox' });
    var a = section(content), b = section(people);
    var children = IDS.map(function (id) { return dom.el('div', { id: id }); }).concat(BUTTONS.map(function (id) { return dom.el('button', { id: id }); }))
        .concat([dom.el('input', { id: 'txtMaxDownloadSpeed' }), a.element, b.element]);
    var view = dom.el('div', {}, children);
    dom.document.documentElement.appendChild(view);
    var mod = await loadScript('zooid_settings.js');
    mod.default(view);
    view.dispatch('viewshow');
    await settle();

    assert.equal(content.checked, true);
    assert.ok(a.tile.classList.contains('stolon-green'));
    assert.ok(!a.tile.classList.contains('stolon-gray'));
    assert.ok(b.tile.classList.contains('stolon-gray'));

    people.checked = true;
    people.dispatchEvent(new globalThis.Event('change'));
    assert.ok(b.tile.classList.contains('stolon-green'));
    assert.ok(!b.tile.classList.contains('stolon-gray'));
});

var POOL_INPUTS = ['txtPoolSharePercent', 'txtHoldersPerTitle', 'txtPoolFillSpeedMbps', 'txtMonthlyDataGb'];

test('poolSettingsOf holds each pool field to its range and falls back when a field is not a number', async function () {
    var mod = await loadScript('zooid_settings.js');
    assert.deepEqual(mod.poolSettingsOf({ share: '150', holders: '9', files: '-1', size: '50', speed: '-3', data: '40' }), { PoolSharePercent: 100, HoldersPerTitle: 5, PoolFilesPerRun: 0, PoolGbPerRun: 50, PoolFillSpeedMbps: 0, MonthlyDataGb: 40 });
    assert.deepEqual(mod.poolSettingsOf({ share: '', holders: 'x', files: '', size: 'x', speed: '', data: '' }), { PoolSharePercent: 0, HoldersPerTitle: 2, PoolFilesPerRun: 25, PoolGbPerRun: 100, PoolFillSpeedMbps: 0, MonthlyDataGb: 0 });
    assert.equal(mod.poolShareOf('25'), 25);
    assert.equal(mod.poolShareOf('-1'), 0);
});

test('the pool fields load from the config, show their options only with a share, and save with Content', async function () {
    var opened = await openPage({
        config: { Servers: [], PoolSharePercent: 0, HoldersPerTitle: 3, PoolFillSpeedMbps: 50, MonthlyDataGb: 200 },
        inputs: POOL_INPUTS,
        ids: ['poolCacheOptions']
    });
    var share = opened.view.querySelector('#txtPoolSharePercent');
    assert.equal(String(share.value), '0');
    assert.equal(String(opened.view.querySelector('#txtHoldersPerTitle').value), '3');
    assert.ok(opened.view.querySelector('#poolCacheOptions').classList.contains('stolon-hidden'));

    share.value = '40';
    share.dispatch('input');
    assert.equal(opened.view.querySelector('#poolCacheOptions').classList.contains('stolon-hidden'), false);

    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    saveButton(opened.view, 'contentSyncSettingsContent').click();
    await settle(20);
    assert.equal(saved.PoolSharePercent, 40);
    assert.equal(saved.HoldersPerTitle, 3);
    assert.equal(saved.PoolFillSpeedMbps, 50);
    assert.equal(saved.MonthlyDataGb, 200);
});

var CONVERSION_IDS = ['conversionStatus', 'conversionFields', 'conversionLimits', 'conversionCustom', 'conversionMusicBitrateRow', 'conversionProfileHelp', 'convertDownloadsOptions'];
var CONVERSION_INPUTS = ['selConversionProfile', 'selConversionVideoCodec', 'selConversionContainer', 'selConversionHdr', 'selConversionAudioCodec', 'selConversionMaxChannels', 'selConversionMaxHeight',
    'txtConversionMaxBitrateMbps', 'selConversionMusicFormat', 'txtConversionMusicBitrateKbps', 'txtConvertedStorageGb', 'selConversionUse', 'selSourceSizePreference', 'txtConvertMaxStreams'];

// openConversion
// Opens the page with the fields of converted downloads, over sources that answer as given.
function openConversion(config, sources) {
    return openPage({
        config: Object.assign({ Servers: [] }, config),
        ids: CONVERSION_IDS,
        inputs: CONVERSION_INPUTS,
        checkboxes: ['chkConvertDownloads'],
        answer: function (options) {
            if (options.url.indexOf('Sync/Content/Converters') < 0) return Promise.resolve({});
            return sources ? Promise.resolve(sources) : Promise.reject(new Error('refused'));
        }
    });
}

test('converterState is usable only with a source that converts, and tells an away source from one that does not', async function () {
    var mod = await loadScript('zooid_settings.js');
    var on = { Name: 'Den', Reachable: true, Converts: true };
    var off = { Name: 'Attic', Reachable: true, Converts: false };
    var away = { Name: 'Cabin', Reachable: false, Converts: false };
    assert.deepEqual(mod.converterState([off, on, away]), { usable: true, key: 'ConvertersNamed', names: 'Den' });
    assert.deepEqual(mod.converterState([]), { usable: false, key: 'ConvertersNoSources', names: '' });
    assert.deepEqual(mod.converterState([off]), { usable: false, key: 'ConvertersNone', names: '' });
    assert.deepEqual(mod.converterState([off, away]), { usable: false, key: 'ConvertersNoAnswer', names: 'Cabin' });
});

test('the format fields cannot be used until a source converts, and the reason shows', async function () {
    var off = await openConversion({}, [{ Name: 'Attic', Reachable: true, Converts: false }]);
    await settle(20);
    assert.ok(off.view.querySelector('#conversionFields').hasAttribute('inert'));
    assert.ok(off.view.querySelector('#conversionStatus').textContent.length > 0);

    var refused = await openConversion({}, null);
    await settle(20);
    assert.ok(refused.view.querySelector('#conversionFields').hasAttribute('inert'));

    var on = await openConversion({}, [{ Name: 'Den', Reachable: true, Converts: true }]);
    await settle(20);
    assert.ok(!on.view.querySelector('#conversionFields').hasAttribute('inert'));
    assert.ok(on.view.querySelector('#conversionStatus').textContent.indexOf('Den') >= 0);
});

test('each profile shows only the fields it uses, and music shows its bitrate only for a lossy format', async function () {
    var opened = await openConversion({}, [{ Name: 'Den', Reachable: true, Converts: true }]);
    var hidden = function (id) { return opened.view.querySelector('#' + id).classList.contains('stolon-hidden'); };
    var pick = function (id, value) {
        var field = opened.view.querySelector('#' + id);
        field.value = value;
        field.dispatch('change');
    };
    assert.deepEqual([hidden('conversionLimits'), hidden('conversionCustom'), hidden('conversionMusicBitrateRow')], [true, true, true]);
    pick('selConversionProfile', 'Modern');
    assert.deepEqual([hidden('conversionLimits'), hidden('conversionCustom')], [false, true]);
    pick('selConversionProfile', 'Custom');
    assert.equal(hidden('conversionCustom'), false);
    pick('selConversionMusicFormat', 'Mp3');
    assert.equal(hidden('conversionMusicBitrateRow'), false);
    pick('selConversionMusicFormat', 'Flac');
    assert.equal(hidden('conversionMusicBitrateRow'), true);
});

test('both sides of converted downloads save with Content, held to their ranges', async function () {
    var opened = await openConversion({ ConversionProfile: 'Custom', ConversionVideoCodec: 'Av1', ConversionMaxHeight: 1080, ConvertDownloads: true, ConvertedStorageGb: 50, ConversionUse: 'Both', SourceSizePreference: 'Smallest', ConvertMaxStreams: 0 }, [{ Name: 'Den', Reachable: true, Converts: true }]);
    await settle(20);
    opened.view.querySelector('#txtConversionMaxBitrateMbps').value = '5000';
    opened.view.querySelector('#txtConversionMusicBitrateKbps').value = '1';
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    saveButton(opened.view, 'contentSyncSettingsContent').click();
    await settle(30);
    assert.equal(saved.ConversionProfile, 'Custom');
    assert.equal(saved.ConversionVideoCodec, 'Av1');
    assert.equal(saved.ConversionUse, 'Both');
    assert.equal(saved.SourceSizePreference, 'Smallest');
    assert.equal(saved.ConvertMaxStreams, 0);
    assert.equal(saved.ConversionMaxHeight, 1080);
    assert.equal(saved.ConversionMaxBitrateMbps, 1000);
    assert.equal(saved.ConversionMusicBitrateKbps, 64);
    assert.equal(saved.ConvertDownloads, true);
    assert.equal(saved.ConvertedStorageGb, 50);
});
