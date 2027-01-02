// zooid_settings.test.mjs
// Tests for zooid_settings.js: that a load failure and every result show on a status line
// and never in an alert, that a cache delete asks first, that a saved section posts its fields, and the pool cache's fields.

import { test } from 'node:test';
import assert from 'node:assert/strict';
import { installPage, loadScript, settle, clickDialogButton, dialogText, statusText } from './support.mjs';

globalThis.setTimeout = function () { return 1; };
globalThis.clearTimeout = function () {};
globalThis.setInterval = function () { return 1; };

var IDS = ['settingsStatus', 'bandwidthConfigContent', 'linkCacheStatus', 'contentSyncSettingsContent', 'conversionSettingsContent', 'processingConfigContent'];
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
        .concat(opts.elements ? opts.elements(page.dom) : []);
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

// cell
// Finds a table's control by its name, such as Normal for Downloads.
function cell(opened, tableId, name) {
    return Array.from(opened.view.querySelectorAll('#' + tableId + ' input, #' + tableId + ' select')).find(function (control) { return control.getAttribute('aria-label') === name; }) || null;
}

// fill
// Puts a value in a control as typing or picking does.
function fill(control, value) {
    control.value = value;
    control.dispatchEvent(new Event('input', { bubbles: true }));
    control.dispatchEvent(new Event('change', { bubbles: true }));
}

// savedBy
// Saves a section and returns the config it stored.
async function savedBy(opened, contentId) {
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    saveButton(opened.view, contentId).click();
    await settle(30);
    return saved;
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
    var opened = await openPage({ config: { Servers: [{ Key: 'k1', Mode: 'Push', AllowLinking: true, LinkStreamSpeedMbps: 25, LinkScheduledStreamSpeedMbps: 10 }] }, ids: ['bandwidthTable'] });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    fill(cell(opened, 'bandwidthTable', 'Normal for Downloads'), '12');
    saveButton(opened.view, 'bandwidthConfigContent').click();
    await settle(20);
    assert.equal(saved.MaxDownloadSpeed, 12);
    assert.equal(saved.Servers[0].LinkStreamSpeedMbps, 25);
    assert.equal(saved.Servers[0].LinkScheduledStreamSpeedMbps, 10);
});

test('saving the bandwidth posts the changed fields and reports it on the Save Bar', async function () {
    var opened = await openPage({ config: { Servers: [], Untouched: 'kept' }, ids: ['bandwidthTable'] });
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    fill(cell(opened, 'bandwidthTable', 'Normal for Downloads'), '12');
    saveButton(opened.view, 'bandwidthConfigContent').click();
    await settle(20);
    assert.equal(saved.MaxDownloadSpeed, 12);
    assert.equal(saved.DownloadSpeedUnit, undefined);
    assert.equal(saved.Untouched, 'kept');
    var status = barStatus(opened.view, 'bandwidthConfigContent');
    assert.equal(statusText(status), 'Bandwidth saved.');
    assert.ok(status.classList.contains('stolon-status-ok'));
});

test('the scheduled speed and its hours show while the schedule is on, and save in whole hours', async function () {
    var opened = await openPage({
        config: { Servers: [], MaxDownloadSpeed: 80, EnableBandwidthScheduling: true, ScheduledDownloadSpeed: 20, ScheduledStartHour: 22, ScheduledEndHour: 6 },
        ids: ['bandwidthTable'],
        checkboxes: ['chkEnableBandwidthScheduling']
    });
    assert.equal(cell(opened, 'bandwidthTable', 'Normal for Hours').value, '22:00');
    assert.equal(cell(opened, 'bandwidthTable', 'Scheduled for Hours').value, '06:00');
    fill(cell(opened, 'bandwidthTable', 'Scheduled for Hours'), '07:00');
    var saved = await savedBy(opened, 'bandwidthConfigContent');
    assert.deepEqual([saved.MaxDownloadSpeed, saved.ScheduledDownloadSpeed, saved.ScheduledStartHour, saved.ScheduledEndHour], [80, 20, 22, 7]);

    var toggle = opened.view.querySelector('#chkEnableBandwidthScheduling');
    toggle.checked = false;
    toggle.dispatchEvent(new Event('change', { bubbles: true }));
    assert.equal(cell(opened, 'bandwidthTable', 'Normal for Hours'), null);
    saved = await savedBy(opened, 'bandwidthConfigContent');
    assert.deepEqual([saved.EnableBandwidthScheduling, saved.ScheduledDownloadSpeed, saved.ScheduledStartHour, saved.ScheduledEndHour], [false, 20, 22, 7], 'what is hidden stays as it was');
});

test('the change retries fill their table and save held to their ranges', async function () {
    var opened = await openPage({ config: { Servers: [], HintRetrySeconds: 45, HintRetryMaxMinutes: 90, HintMaxRetries: 3, HintRefusedRetryMinutes: 20, HintRefusedMaxRetries: 4 }, ids: ['retryTable'] });
    assert.equal(cell(opened, 'retryTable', 'Refused for Longest wait'), null, 'a refusal has a fixed wait');
    fill(cell(opened, 'retryTable', 'No answer for First wait'), '1');
    fill(cell(opened, 'retryTable', 'Refused for Max tries'), '7');
    var saved = await savedBy(opened, 'processingConfigContent');
    assert.deepEqual([saved.HintRetrySeconds, saved.HintRetryMaxMinutes, saved.HintMaxRetries, saved.HintRefusedRetryMinutes, saved.HintRefusedMaxRetries], [5, 90, 3, 20, 7]);
});

test('Content saves its approvals, its folders, and the link streams of each linked server', async function () {
    var linked = { Key: 'den', Name: 'Den', Mode: 'Pull', LinkTakeMaxStreams: 2, LibraryMappings: [{ StorageMode: 'Link' }] };
    var copied = { Key: 'attic', Name: 'Attic', Mode: 'Pull', LinkTakeMaxStreams: 9, LibraryMappings: [{ StorageMode: 'Copy' }] };
    var opened = await openPage({
        config: { Servers: [linked, copied], MissingContentAction: 'Ignore', RecyclingBinPath: '/bin', TempDownloadPath: '/tmp/zooid', LinkCachePath: '/cache', LinkMaxStreamsTotal: 6 },
        ids: ['approvalTable', 'linkStreamTable', 'pathRecyclingBinPath', 'pathTempDownloadPath', 'pathLinkCachePath']
    });
    assert.equal(cell(opened, 'approvalTable', 'Action for Removed files').value, 'Ignore');
    assert.equal(opened.view.querySelectorAll('#linkStreamTable input').length, 2, 'only a server with links has a row');
    fill(cell(opened, 'approvalTable', 'Action for New files'), 'RequireApproval');
    fill(opened.view.querySelectorAll('#linkStreamTable input')[1], '4');
    fill(opened.view.querySelector('#pathRecyclingBinPath input'), '/other');
    fill(opened.view.querySelector('#pathTempDownloadPath input'), '');
    var saved = await savedBy(opened, 'contentSyncSettingsContent');
    assert.deepEqual([saved.DownloadNewContentMode, saved.ReplaceExistingContentMode, saved.MissingContentAction], ['RequireApproval', 'Enabled', 'Ignore']);
    assert.deepEqual([saved.LinkMaxStreamsTotal, saved.Servers[0].LinkTakeMaxStreams, saved.Servers[1].LinkTakeMaxStreams], [6, 4, 9]);
    assert.deepEqual([saved.RecyclingBinPath, saved.TempDownloadPath, saved.LinkCachePath], ['/other', null, '/cache']);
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
        .concat([a.element, b.element]);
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

var CONVERSION_IDS = ['conversionStatus', 'conversionFields', 'conversionFallback', 'convertDownloadsOptions', 'rowContainers', 'rowVideoCodecs', 'rowAudioCodecs', 'rowMusicFormats', 'listContainers', 'listVideoCodecs', 'listHdr', 'listAudioCodecs', 'listMusicFormats'];
var CONVERSION_INPUTS = ['selConversionMaxChannels', 'selConversionMaxHeight', 'txtConversionMaxBitrateMbps', 'txtConversionMusicBitrateKbps', 'txtConvertedStorageGb', 'txtConvertMaxStreams'];

// What each select can make.
var TARGETS = {
    selConversionContainer: ['Mp4', 'Mkv'],
    selConversionVideoCodec: ['Avc', 'Hevc', 'Av1'],
    selConversionAudioCodec: ['Aac', 'Ac3', 'Eac3', 'Opus', 'Flac'],
    selConversionMusicFormat: ['Aac', 'Mp3', 'Opus', 'Flac']
};

// openConversion
// Opens the page with the fields of converted downloads, over sources that answer as given.
function openConversion(config, sources) {
    return openPage({
        config: Object.assign({ Servers: [] }, config),
        ids: CONVERSION_IDS,
        inputs: CONVERSION_INPUTS,
        checkboxes: ['chkConvertDownloads'],
        elements: function (dom) {
            var pills = ['Downloads', 'Streams', 'All'].map(function (value) { return dom.el('button', { class: 'stolon-pill', 'data-value': value }); });
            return [dom.el('div', { id: 'conversionUse', class: 'stolon-pill-group' }, pills)].concat(Object.keys(TARGETS).map(function (id) { return dom.el('select', { id: id }, TARGETS[id].map(function (value) { return dom.el('option', { value: value }); })); }));
        },
        answer: function (options) {
            if (options.url.indexOf('Sync/Content/Converters') < 0) return Promise.resolve({});
            return sources ? Promise.resolve(sources) : Promise.reject(new Error('refused'));
        }
    });
}

// pick
// Opens a profile's list and picks a choice by its name.
function pick(opened, list, label) {
    opened.view.querySelector('#list' + list + ' input').dispatch('focus');
    Array.from(opened.view.querySelectorAll('#list' + list + ' .stolon-combo-option')).find(function (option) { return option.textContent === label; }).dispatch('mousedown');
}

// drop
// Removes a choice from a profile's list with its chip's button.
function drop(opened, list, label) {
    Array.from(opened.view.querySelectorAll('#list' + list + ' .stolon-tags button')).find(function (button) { return (button.getAttribute('aria-label') || '').endsWith(' ' + label); }).click();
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

test('what anything else becomes is offered only from what is picked, and hides while there is nothing to choose', async function () {
    var opened = await openConversion({ ConversionVideoCodecs: ['Hevc', 'Vp9'], ConversionVideoCodec: 'Hevc' }, [{ Name: 'Den', Reachable: true, Converts: true }]);
    await settle(20);
    var select = opened.view.querySelector('#selConversionVideoCodec');
    var offered = function () { return Array.from(select.options).filter(function (o) { return !o.disabled; }).map(function (o) { return o.value; }); };
    var hidden = function (id) { return opened.view.querySelector('#' + id).classList.contains('stolon-hidden'); };
    assert.deepEqual([offered(), hidden('rowVideoCodecs')], [['Hevc'], true], 'VP9 can stay and never be made');
    assert.equal(hidden('rowContainers'), false, 'with nothing picked, every container can be chosen');
    pick(opened, 'VideoCodecs', 'AV1');
    assert.deepEqual([offered(), select.value, hidden('rowVideoCodecs')], [['Hevc', 'Av1'], 'Hevc', false]);
    drop(opened, 'VideoCodecs', 'HEVC');
    assert.deepEqual([offered(), select.value], [['Av1'], 'Av1'], 'a codec that is no longer picked is not made');
    drop(opened, 'VideoCodecs', 'AV1');
    assert.deepEqual(offered(), ['Avc', 'Hevc', 'Av1'], 'with only VP9 picked, every codec that can be made is offered');
});

test('Convert and Fallback show what is saved, say what each fallback takes, and save a change', async function () {
    var opened = await openConversion({ ConversionUse: 'Streams', ConversionFallback: 'HighestQuality' }, [{ Name: 'Den', Reachable: true, Converts: true }]);
    await settle(20);
    var pressed = function () { return Array.from(opened.view.querySelectorAll('#conversionUse button')).filter(function (b) { return b.getAttribute('aria-pressed') === 'true'; }).map(function (b) { return b.getAttribute('data-value'); }); };
    assert.deepEqual(pressed(), ['Streams']);
    var cards = Array.from(opened.view.querySelectorAll('#conversionFallback .stolon-choice'));
    assert.equal(cards.find(function (c) { return c.querySelector('input').checked; }).querySelector('input').value, 'HighestQuality');
    assert.equal(new Set(cards.map(function (c) { return c.querySelector('.stolon-choice-text').textContent; })).size, 4);
    opened.view.querySelectorAll('#conversionUse button')[2].click();
    assert.match(statusText(barStatus(opened.view, 'conversionSettingsContent')), /Unsaved/);
    var saved = await savedBy(opened, 'conversionSettingsContent');
    assert.deepEqual([saved.ConversionUse, saved.ConversionFallback], ['All', 'HighestQuality']);
});

test('both sides of converted downloads save together, held to their ranges', async function () {
    var opened = await openConversion({ ConversionContainers: ['Mkv'], ConversionContainer: 'Mkv', ConversionVideoCodecs: ['Avc', 'Av1'], ConversionVideoCodec: 'Av1', ConversionHdr: ['Hdr10'], ConversionAudioCodecs: ['Dts'], ConversionMusicFormats: ['Alac', 'Mp3'], ConversionMusicFormat: 'Mp3', ConversionMaxHeight: 1080, ConvertDownloads: true, ConvertedStorageGb: 50, ConversionUse: 'All', ConversionFallback: 'SmallestFile', ConvertMaxStreams: 0 }, [{ Name: 'Den', Reachable: true, Converts: true }]);
    await settle(20);
    opened.view.querySelector('#txtConversionMaxBitrateMbps').value = '5000';
    opened.view.querySelector('#txtConversionMusicBitrateKbps').value = '1';
    pick(opened, 'AudioCodecs', 'AC3');
    var saved = null;
    globalThis.ApiClient.updatePluginConfiguration = function (id, config) { saved = config; return Promise.resolve(); };
    saveButton(opened.view, 'conversionSettingsContent').click();
    await settle(30);
    assert.deepEqual([saved.ConversionContainers, saved.ConversionContainer], [['Mkv'], 'Mkv']);
    assert.deepEqual([saved.ConversionVideoCodecs, saved.ConversionVideoCodec], [['Avc', 'Av1'], 'Av1']);
    assert.deepEqual([saved.ConversionAudioCodecs, saved.ConversionAudioCodec], [['Ac3', 'Dts'], 'Ac3']);
    assert.deepEqual([saved.ConversionMusicFormats, saved.ConversionMusicFormat], [['Mp3', 'Alac'], 'Mp3']);
    assert.deepEqual(saved.ConversionHdr, ['Hdr10']);
    assert.equal(saved.ConversionUse, 'All');
    assert.equal(saved.ConversionFallback, 'SmallestFile');
    assert.equal(saved.ConvertMaxStreams, 0);
    assert.equal(saved.ConversionMaxHeight, 1080);
    assert.equal(saved.ConversionMaxBitrateMbps, 1000);
    assert.equal(saved.ConversionMusicBitrateKbps, 64);
    assert.equal(saved.ConvertDownloads, true);
    assert.equal(saved.ConvertedStorageGb, 50);

    opened.view.querySelector('#txtConversionMusicBitrateKbps').value = '0';
    saveButton(opened.view, 'conversionSettingsContent').click();
    await settle(30);
    assert.equal(saved.ConversionMusicBitrateKbps, 0, '0 is no limit');
});
