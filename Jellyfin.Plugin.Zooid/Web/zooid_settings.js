// zooid_settings.js
// The Settings page: bandwidth, processing, and one section for each sync type.

import * as zooidModule from './configurationpage?name=zooid_shared.js';

// wholeIn
// Reads a field's text as a whole number held to a range, or a fallback when it is not a number.
//
// Inputs
// text [string]: The field's text.
// low [number]: The least it may be.
// high [number]: The most it may be, or Infinity.
// fallback [number]: The value when the text is not a number.
//
// Output
// [number]: The number.
function wholeIn(text, low, high, fallback) {
    var value = parseInt(text, 10);
    return isNaN(value) ? fallback : Math.min(high, Math.max(low, value));
}

// poolShareOf
// Reads Pool share from its field, 0 to 100, with 0 for anything that is not a number.
//
// Inputs
// text [string]: The field's text.
//
// Output
// [number]: The share in percent.
export function poolShareOf(text) {
    return wholeIn(text, 0, 100, 0);
}

// poolSettingsOf
// Reads the pool cache's fields into the settings they save, each held to its range.
//
// Inputs
// fields [object]: The text of share, holders, files, size, speed, and data.
//
// Output
// [object]: PoolSharePercent, HoldersPerTitle, PoolFilesPerRun, PoolGbPerRun, PoolFillSpeedMbps, and MonthlyDataGb.
export function poolSettingsOf(fields) {
    return {
        PoolSharePercent: poolShareOf(fields.share),
        HoldersPerTitle: wholeIn(fields.holders, 1, 5, 2),
        PoolFilesPerRun: wholeIn(fields.files, 0, 100000, 25),
        PoolGbPerRun: wholeIn(fields.size, 0, 1000000, 100),
        PoolFillSpeedMbps: wholeIn(fields.speed, 0, 100000, 0),
        MonthlyDataGb: wholeIn(fields.data, 0, 1000000, 0)
    };
}

// Each fallback's name and what it takes.
var FALLBACKS = [
    { value: 'Closest', name: 'OptionFallbackClosest', text: 'HelpFallbackClosest' },
    { value: 'HighestQuality', name: 'VersionRuleHighestQuality', text: 'HelpFallbackQuality' },
    { value: 'SmallestFile', name: 'OptionFallbackSmallest', text: 'HelpFallbackSmallest' },
    { value: 'FirstAvailable', name: 'OptionFallbackFirst', text: 'HelpFallbackFirst' }
];

// The lists of the two profiles: the label's key, the select that says what anything outside the list becomes, and the choices.
// HDR has no select, since SDR is what other HDR becomes.
var PROFILE_LISTS = {
    Containers: {
        label: 'LabelContainers',
        target: 'selConversionContainer',
        options: [{ value: 'Mp4', label: 'MP4' }, { value: 'Mkv', label: 'MKV' }, { value: 'Webm', label: 'WebM' }, { value: 'Mov', label: 'MOV' }, { value: 'Ts', label: 'TS' }, { value: 'Avi', label: 'AVI' }]
    },
    VideoCodecs: {
        label: 'LabelVideoCodecs',
        target: 'selConversionVideoCodec',
        options: [{ value: 'Avc', label: 'AVC' }, { value: 'Hevc', label: 'HEVC' }, { value: 'Av1', label: 'AV1' }, { value: 'Vp9', label: 'VP9' }, { value: 'Mpeg2', label: 'MPEG-2' }, { value: 'Vc1', label: 'VC-1' }]
    },
    Hdr: {
        label: null,
        target: null,
        options: [{ value: 'Sdr', label: 'SDR' }, { value: 'Hdr10', label: 'HDR10' }, { value: 'Hlg', label: 'HLG' }, { value: 'Dv', label: 'Dolby Vision' }]
    },
    AudioCodecs: {
        label: 'LabelAudioCodecs',
        target: 'selConversionAudioCodec',
        options: [{ value: 'Aac', label: 'AAC' }, { value: 'Ac3', label: 'AC3' }, { value: 'Eac3', label: 'EAC3' }, { value: 'Opus', label: 'Opus' }, { value: 'Flac', label: 'FLAC' }, { value: 'Mp3', label: 'MP3' }, { value: 'Dts', label: 'DTS' }, { value: 'Truehd', label: 'TrueHD' }]
    },
    MusicFormats: {
        label: 'LabelMusicFormats',
        target: 'selConversionMusicFormat',
        options: [{ value: 'Aac', label: 'AAC' }, { value: 'Mp3', label: 'MP3' }, { value: 'Opus', label: 'Opus' }, { value: 'Flac', label: 'FLAC' }, { value: 'Alac', label: 'ALAC' }, { value: 'Vorbis', label: 'Vorbis' }]
    }
};

// converterState
// Says whether converted downloads can be asked for, from what each source answered, and the message that explains it.
//
// Inputs
// sources [object[]]: One entry per source, with Name, Reachable, and Converts.
//
// Output
// [object]: usable, and the message's key and names.
export function converterState(sources) {
    var names = function (list) { return list.map(function (s) { return s.Name; }).join(', '); };
    var converting = sources.filter(function (s) { return s.Converts; });
    var silent = sources.filter(function (s) { return !s.Reachable; });
    if (converting.length) return { usable: true, key: 'ConvertersNamed', names: names(converting) };
    if (!sources.length) return { usable: false, key: 'ConvertersNoSources', names: '' };
    return silent.length ? { usable: false, key: 'ConvertersNoAnswer', names: names(silent) } : { usable: false, key: 'ConvertersNone', names: '' };
}

// zooid_settings
// Builds the Settings page. It loads the config into each section, saves a section on its own, and resets
// sync tables after a question.
//
// Inputs
// view [HTMLElement]: The page the dashboard passes to the controller.
export default function (view) {
    'use strict';

    var ZooidShared = null;
    var confirmDialog = null;

    // Helpers called by bare name, taken from the shared bag.
    var escapeHtml, apiRequest, bindClick, setChecked, getChecked, setValue, getValue, getIntValue, getEl, setVisible;

    // Stolon runs bindPage once and loadConfig each time the page shows.
    var made = zooidModule.createZooidPage(view, { page: 'zooid_settings', bind: function () { bindPage(); }, load: function () { loadConfig(); } });
    ZooidShared = made.shared;
    confirmDialog = zooidModule.confirmDialog;
    ({ escapeHtml, apiRequest, bindClick, setChecked, getChecked, setValue, getValue, getIntValue, getEl, setVisible } = ZooidShared.pageHelpers());


    var currentConfig = null;

    // The Save Bar that ends each section.
    var saveBars = zooidModule.createSaveBars(made.page);

    // saveSection
    // Saves one section for its Save Bar through Stolon's saveConfigWith, which reads the config again and applies
    // only the section's fields. The config is replaced only once a save has landed, so the page never holds a
    // change the server did not keep.
    //
    // Inputs
    // mutator [function]: Changes the fresh config in place.
    //
    // Output
    // [Promise]: Resolves once the save landed, and rejects when it did not.
    function saveSection(mutator) {
        return ZooidShared.saveConfigWith(mutator).then(function (saved) {
            currentConfig = saved;
        });
    }

    // The page's Stolon fields that hold their own value, by the id of their place on the page.
    var kitFields = {};

    // kitField
    // Builds a Stolon field in its place the first time it is asked for. Its control marks the section unsaved by itself.
    //
    // Inputs
    // id [string]: The id of the field's place.
    // build [function]: Returns the field's handle.
    //
    // Output
    // [object]: The handle, or null when the page has no place for it.
    function kitField(id, build) {
        var host = getEl(id);
        if (!host || kitFields[id]) return kitFields[id] || null;
        kitFields[id] = build();
        host.appendChild(kitFields[id].element);
        return kitFields[id];
    }

    // changed
    // Marks a section unsaved, for a field that reports its changes in code only.
    //
    // Inputs
    // id [string]: The id of the section's content.
    function changed(id) {
        if (barsBySection[id]) saveBars.markDirty(barsBySection[id]);
    }

    // folderField
    // Builds a folder's field, with Browse for the server's own folders. An empty one uses the default.
    //
    // Inputs
    // id [string]: The id of the field's place.
    // label [string]: The label's key.
    // help [string]: The help text's key.
    // placeholder [string]: Shown while the field is empty.
    //
    // Output
    // [object]: The field's handle, or null when the page has no place for it.
    function folderField(id, label, help, placeholder) {
        return kitField(id, function () {
            return zooidModule.createFolderPicker({
                label: ZooidShared.t.tr(label),
                description: ZooidShared.t.tr(help),
                placeholder: placeholder,
                onChange: function () { changed('contentSyncSettingsContent'); }
            });
        });
    }

    // contentFolders
    // Builds the three folders Content uses.
    //
    // Output
    // [object]: The fields, by the config's name for each.
    function contentFolders() {
        var standard = ZooidShared.t.tr('Default');
        return {
            RecyclingBinPath: folderField('pathRecyclingBinPath', 'LabelRecyclingBinPath', 'HelpSetsFolderBin', ''),
            TempDownloadPath: folderField('pathTempDownloadPath', 'LabelTemporaryFolder', 'HelpSetsWhereDownloadsWait', standard),
            LinkCachePath: folderField('pathLinkCachePath', 'LabelCacheLocation', 'HelpKeepsFilesZooidLinks', standard)
        };
    }

    // approvalGrid
    // Builds the table that says what happens to new, changed, and removed files.
    //
    // Output
    // [object]: The table's handle, or null when the page has no place for it.
    function approvalGrid() {
        var tr = function (key) { return ZooidShared.t.tr(key); };
        var choices = function (pairs) { return pairs.map(function (pair) { return { value: pair[0], label: tr(pair[1]) }; }); };
        return kitField('approvalTable', function () {
            return zooidModule.createMatrixGrid({
                label: tr('HeaderApprovals'),
                rowHeader: tr('ColumnChange'),
                columns: [{ key: 'mode', label: tr('ColumnAction'), type: 'select', options: choices([['Enabled', 'OptionEnabled'], ['RequireApproval', 'OptionRequireApproval'], ['Disabled', 'Disabled']]) }],
                rows: [
                    { key: 'DownloadNewContentMode', label: tr('LabelNewFiles'), hint: tr('HintMissingHere') },
                    { key: 'ReplaceExistingContentMode', label: tr('LabelChangedFiles'), hint: tr('HintDifferSource') },
                    { key: 'MissingContentAction', label: tr('LabelRemovedFiles'), hint: tr('HintGoneSource'), cells: { mode: { options: choices([['Keep', 'OptionKeep'], ['Delete', 'Delete'], ['DeleteAfterApproval', 'OptionDeleteAfterApproval'], ['Ignore', 'ButtonIgnore']]) } } }
                ],
                note: tr('HelpIgnoreKeepsFilesHides')
            });
        });
    }

    // linkStreamGrid
    // Builds the table of how many links this server streams at once, in all and from each server.
    //
    // Output
    // [object]: The table's handle, or null when the page has no place for it.
    function linkStreamGrid() {
        var tr = function (key) { return ZooidShared.t.tr(key); };
        return kitField('linkStreamTable', function () {
            return zooidModule.createMatrixGrid({
                label: tr('HeaderLinkStreams'),
                rowHeader: tr('HeaderLinkStreams'),
                columns: [{ key: 'most', label: tr('ColumnAtOnce'), type: 'number', min: 0, max: 1000, step: 1 }],
                rows: [],
                note: tr('HelpStreamsFilmHighestRanked')
            });
        });
    }

    function loadContentSettings(config) {
        setChecked('chkEnableContentSync', config.EnableContentSync || false);
        setChecked('chkDetectUpdatedFiles', config.DetectUpdatedFiles !== false);
        setChecked('chkMirrorSyncedCollections', config.MirrorSyncedCollections !== false);
        setChecked('chkIncludeCompanionFiles', config.IncludeCompanionFiles || false);
        setChecked('chkTakeLinkImagesFromSource', config.TakeLinkImagesFromSource !== false);
        setChecked('chkStreamLinksDirectly', config.StreamLinksDirectly !== false);
        setValue('selLinkCompatibility', config.LinkCompatibility || 'Disabled');

        // One row per server this one links to: a server it pulls from with a library kept as links.
        var streams = linkStreamGrid();
        if (streams) {
            var linked = ((config && config.Servers) || []).filter(function (server) {
                return server.IsEnabled !== false && zooidModule.pulls(server) && (server.LibraryMappings || []).some(function (m) { return m.IsEnabled !== false && zooidModule.isLink(m); });
            });
            var most = { all: { most: config.LinkMaxStreamsTotal || 0 } };
            linked.forEach(function (server) { most['server:' + server.Key] = { most: server.LinkTakeMaxStreams || 0 }; });
            streams.setValue(most);
            streams.setRows([{ key: 'all', label: ZooidShared.t.tr('LabelAllServers'), hint: ZooidShared.t.tr('HintLinksServerStreams') }].concat(linked.map(function (server) {
                return { key: 'server:' + server.Key, label: ZooidShared.t.format('LabelLinksFromServer', ZooidShared.serverDisplayName(server)), hint: ZooidShared.t.tr('HintLinksTakenAtOnce') };
            })));
        }

        setValue('selLinkCacheSizing', config.LinkCacheSizing || 'Off');
        setValue('txtLinkCacheSizeGb', config.LinkCacheSizeGb || 0);
        setValue('txtLinkCachePercent', config.LinkCachePercent || 50);
        setValue('txtLinkCacheRetentionDays', config.LinkCacheRetentionDays == null ? 30 : config.LinkCacheRetentionDays);
        setValue('txtLinkCachePreCacheEpisodes', config.LinkCachePreCacheEpisodes == null ? 2 : config.LinkCachePreCacheEpisodes);
        setValue('selLinkCacheRemovalOrder', config.LinkCacheRemovalOrder || 'LastPlayed');
        setValue('txtPoolSharePercent', config.PoolSharePercent || 0);
        setValue('txtHoldersPerTitle', config.HoldersPerTitle || 2);
        setValue('txtPoolFilesPerRun', config.PoolFilesPerRun ?? 25);
        setValue('txtPoolGbPerRun', config.PoolGbPerRun ?? 100);
        setValue('txtPoolFillSpeedMbps', config.PoolFillSpeedMbps || 0);
        setValue('txtMonthlyDataGb', config.MonthlyDataGb || 0);
        loadLinkCacheStatus();
        var approvals = approvalGrid();
        if (approvals) {
            approvals.setValue({
                DownloadNewContentMode: { mode: config.DownloadNewContentMode || 'Enabled' },
                ReplaceExistingContentMode: { mode: config.ReplaceExistingContentMode || 'Enabled' },
                MissingContentAction: { mode: config.MissingContentAction || 'Keep' }
            });
        }
        setChecked('chkEnableRecyclingBin', config.EnableRecyclingBin || false);
        setValue('txtRecyclingBinRetentionDays', config.RecyclingBinRetentionDays || 7);
        setChecked('chkRemoveEmptyFolders', config.RemoveEmptyFoldersOnDelete || false);
        setValue('txtMaxConcurrentDownloads', config.MaxConcurrentDownloads || 2);
        var folders = contentFolders();
        Object.keys(folders).forEach(function (name) { if (folders[name]) folders[name].setValue(config[name] || ''); });
        setValue('txtMinFreeDiskSpace', config.MinimumFreeDiskSpaceGb == null ? 10 : config.MinimumFreeDiskSpaceGb);

        // The cache's other settings only matter while it is on, and each size choice shows its own field.
        var cacheSizing = getEl('selLinkCacheSizing');
        var reflectCache = function () {
            var sizing = getValue('selLinkCacheSizing', 'Off');
            setVisible('linkCacheOptions', sizing !== 'Off');
            setVisible('linkCacheFixedRow', sizing === 'Fixed');
            setVisible('linkCachePercentRow', sizing === 'Percent');
        };
        if (cacheSizing && !cacheSizing.dataset.bound) {
            cacheSizing.dataset.bound = '1';
            cacheSizing.addEventListener('change', reflectCache);
        }
        reflectCache();

        // The pool's other settings only matter while it has a share.
        var poolShare = getEl('txtPoolSharePercent');
        var reflectPool = function () { setVisible('poolCacheOptions', poolShareOf(getValue('txtPoolSharePercent')) > 0); };
        if (poolShare && !poolShare.dataset.bound) {
            poolShare.dataset.bound = '1';
            poolShare.addEventListener('input', reflectPool);
            poolShare.addEventListener('change', reflectPool);
        }
        reflectPool();
        ZooidShared.bindReveal('chkEnableRecyclingBin', 'recyclingBinSettings');
    }

    // loadConversionSettings
    // Fills both sides of converted downloads, and shows each choice's fields only while they matter.
    //
    // Inputs
    // config [object]: The config to show.
    function loadConversionSettings(config) {
        var choices = conversionChoices();
        if (choices.use) choices.use.set(config.ConversionUse || 'Downloads');
        if (choices.fallback) choices.fallback.set(config.ConversionFallback || 'Closest');
        Object.keys(PROFILE_LISTS).forEach(function (list) {
            var picked = config['Conversion' + list] || [];
            var field = profileList(list);
            if (field) field.setValue(PROFILE_LISTS[list].options.filter(function (option) { return picked.indexOf(option.value) >= 0; }));
        });
        setValue('selConversionContainer', config.ConversionContainer || 'Mp4');
        setValue('selConversionVideoCodec', config.ConversionVideoCodec || 'Hevc');
        setValue('selConversionAudioCodec', config.ConversionAudioCodec || 'Aac');
        setValue('selConversionMusicFormat', config.ConversionMusicFormat || 'Aac');
        setValue('selConversionMaxChannels', config.ConversionMaxChannels || 0);
        setValue('selConversionMaxHeight', config.ConversionMaxHeight || 0);
        setValue('txtConversionMaxBitrateMbps', config.ConversionMaxBitrateMbps || 0);
        setValue('txtConversionMusicBitrateKbps', config.ConversionMusicBitrateKbps || 0);
        setChecked('chkConvertDownloads', config.ConvertDownloads === true);
        setValue('txtConvertMaxStreams', config.ConvertMaxStreams === undefined ? 2 : config.ConvertMaxStreams);
        setValue('txtConvertedStorageGb', config.ConvertedStorageGb || 100);

        Object.keys(PROFILE_LISTS).forEach(reflectTarget);
        loadConverters();
    }

    // The pills of Convert, wired once.
    var conversionUse = null;

    // conversionChoices
    // Builds Convert and Fallback. A change marks the section unsaved.
    //
    // Output
    // [object]: use and fallback, each a handle with get and set, or null when the page has no place for it.
    function conversionChoices() {
        var tr = function (key) { return ZooidShared.t.tr(key); };
        var mark = function () { changed('conversionSettingsContent'); };
        var pills = getEl('conversionUse');
        if (pills && !conversionUse) conversionUse = zooidModule.createPillGroup(pills, { onChange: mark });
        return {
            use: conversionUse,
            fallback: kitField('conversionFallback', function () {
                return zooidModule.createChoiceGroup(null, {
                    label: tr('LabelConversionFallback'),
                    choices: FALLBACKS.map(function (choice) { return { value: choice.value, name: tr(choice.name), text: tr(choice.text) }; }),
                    onChange: mark
                });
            })
        };
    }

    // profileList
    // Builds the picker of one list of a profile the first time it is asked for. A change marks the section unsaved.
    //
    // Inputs
    // list [string]: The list's name.
    //
    // Output
    // [object]: The picker's handle, or null when the page has no place for it.
    function profileList(list) {
        return kitField('list' + list, function () {
            var label = PROFILE_LISTS[list].label;
            return zooidModule.createChipSelect({
                options: PROFILE_LISTS[list].options,
                placeholder: label ? ZooidShared.t.tr(label) : 'HDR',
                onChange: function () {
                    reflectTarget(list);
                    changed('conversionSettingsContent');
                }
            });
        });
    }

    // pickedOf
    // Lists what is picked in one list of a profile, in the order the choices are offered.
    //
    // Inputs
    // list [string]: The list's name.
    //
    // Output
    // [string[]]: The picked values.
    function pickedOf(list) {
        var field = profileList(list);
        var picked = field ? field.getValue() : [];
        return PROFILE_LISTS[list].options.map(function (option) { return option.value; }).filter(function (value) { return picked.indexOf(value) >= 0; });
    }

    // reflectTarget
    // Offers only picked choices as what anything else becomes, or every one while none that can be made is picked.
    // The select hides when one is left, since there is nothing to choose.
    //
    // Inputs
    // list [string]: The list's name.
    function reflectTarget(list) {
        var select = PROFILE_LISTS[list].target && getEl(PROFILE_LISTS[list].target);
        if (!select) return;
        var picked = pickedOf(list);
        var options = Array.from(select.options);
        var made = options.filter(function (option) { return picked.indexOf(option.value) >= 0; });
        var offered = made.length ? made : options;
        options.forEach(function (option) {
            option.hidden = offered.indexOf(option) < 0;
            option.disabled = option.hidden;
        });
        if (!offered.some(function (option) { return option.value === select.value; })) select.value = offered[0].value;
        setVisible('row' + list, offered.length > 1);
    }

    // loadConverters
    // Asks which sources convert downloads, and leaves the fields unusable with the reason while none does.
    function loadConverters() {
        var fields = getEl('conversionFields');
        var status = getEl('conversionStatus');
        if (!fields || !status) return;
        var show = function (usable, text) {
            status.textContent = text;
            status.classList.remove('stolon-hidden');
            fields.classList.toggle('zooid-inactive', !usable);
            if (usable) fields.removeAttribute('inert'); else fields.setAttribute('inert', '');
        };
        apiRequest('Sync/Content/Converters', 'GET').then(function (sources) {
            var state = converterState(sources || []);
            show(state.usable, ZooidShared.t.format(state.key, state.names));
        }).catch(function () {
            show(false, ZooidShared.t.tr('ConvertersUnread'));
        });
    }

    // saveConversionSettings
    // Saves both sides of conversion.
    //
    // Output
    // [Promise]: Resolves once the save landed.
    function saveConversionSettings() {
        return saveSection(readConversionSettings);
    }

    // readConversionSettings
    // Writes both sides of conversion into the config being saved.
    //
    // Inputs
    // config [object]: The config to change.
    function readConversionSettings(config) {
        var choices = conversionChoices();
        config.ConversionUse = (choices.use && choices.use.get()) || 'Downloads';
        config.ConversionFallback = (choices.fallback && choices.fallback.get()) || 'Closest';
        Object.keys(PROFILE_LISTS).forEach(function (list) {
            config['Conversion' + list] = pickedOf(list);
        });
        config.ConversionContainer = getValue('selConversionContainer', 'Mp4');
        config.ConversionVideoCodec = getValue('selConversionVideoCodec', 'Hevc');
        config.ConversionAudioCodec = getValue('selConversionAudioCodec', 'Aac');
        config.ConversionMusicFormat = getValue('selConversionMusicFormat', 'Aac');
        config.ConversionMaxChannels = wholeIn(getValue('selConversionMaxChannels'), 0, 8, 0);
        config.ConversionMaxHeight = wholeIn(getValue('selConversionMaxHeight'), 0, 4320, 0);
        config.ConversionMaxBitrateMbps = wholeIn(getValue('txtConversionMaxBitrateMbps'), 0, 1000, 0);
        config.ConversionMusicBitrateKbps = Number(getValue('txtConversionMusicBitrateKbps')) > 0 ? wholeIn(getValue('txtConversionMusicBitrateKbps'), 64, 512, 256) : 0;
        config.ConvertDownloads = getChecked('chkConvertDownloads');
        config.ConvertMaxStreams = wholeIn(getValue('txtConvertMaxStreams'), 0, 20, 2);
        config.ConvertedStorageGb = wholeIn(getValue('txtConvertedStorageGb'), 1, 100000, 100);
    }

    // bandwidthGrid
    // Builds the table of download speeds. The Hours row holds when the scheduled speed starts and ends, in whole hours.
    // A window may run past midnight, and equal times run all day.
    //
    // Output
    // [object]: The table's handle, or null when the page has no place for it.
    function bandwidthGrid() {
        var tr = function (key) { return ZooidShared.t.tr(key); };
        return kitField('bandwidthTable', function () {
            return zooidModule.createMatrixGrid({
                label: tr('HeaderBandwidth'),
                columns: [
                    { key: 'normal', label: tr('Normal'), type: 'number', min: 0, step: 1, unit: tr('UnitMbps') },
                    { key: 'scheduled', label: tr('ColumnScheduled'), type: 'number', min: 0, step: 1, unit: tr('UnitMbps') }
                ],
                rows: []
            });
        });
    }

    // reflectSchedule
    // Shows the scheduled speed and its hours only while the schedule is on.
    function reflectSchedule() {
        var grid = bandwidthGrid();
        if (!grid) return;
        var tr = function (key) { return ZooidShared.t.tr(key); };
        var on = getChecked('chkEnableBandwidthScheduling');
        var time = { type: 'time', unit: '', step: 3600 };
        var rows = [{ key: 'downloads', label: tr('DownloadManager'), hint: tr('HintSharedDownloadHere') }];
        if (on) rows.push({ key: 'hours', label: tr('LabelHours'), cells: { normal: time, scheduled: time } });
        grid.setRows(rows);
        grid.setColumnHidden('scheduled', !on);
        setVisible('scheduleHoursHelp', on);
    }

    function loadBandwidthSettings(config) {
        setChecked('chkEnableBandwidthScheduling', config.EnableBandwidthScheduling || false);
        var grid = bandwidthGrid();
        if (grid) {
            grid.setValue({
                downloads: { normal: config.MaxDownloadSpeed || 0, scheduled: config.ScheduledDownloadSpeed || 0 },
                hours: { normal: zooidModule.fromHours(config.ScheduledStartHour || 0), scheduled: zooidModule.fromHours(config.ScheduledEndHour == null ? 6 : config.ScheduledEndHour) }
            });
        }

        var scheduleToggle = getEl('chkEnableBandwidthScheduling');
        if (scheduleToggle && !scheduleToggle.dataset.bound) {
            scheduleToggle.dataset.bound = '1';
            scheduleToggle.addEventListener('change', reflectSchedule);
        }
        reflectSchedule();
    }

    function saveBandwidthSettings() {
        return saveSection(function (config) {
            config.EnableBandwidthScheduling = getChecked('chkEnableBandwidthScheduling');
            var grid = bandwidthGrid();
            if (!grid) return;
            var values = grid.getValue();
            config.MaxDownloadSpeed = wholeIn(values.downloads.normal, 0, Infinity, 0);
            config.ScheduledDownloadSpeed = wholeIn(values.downloads.scheduled, 0, Infinity, 0);
            config.ScheduledStartHour = Math.floor(zooidModule.toHours(values.hours.normal) || 0);
            config.ScheduledEndHour = Math.floor(zooidModule.toHours(values.hours.scheduled) || 0);
        });
    }

    // What the link cache holds now, shown under its settings.
    function loadLinkCacheStatus() {
        var status = getEl('linkCacheStatus');
        if (!status) return;
        apiRequest('Cache/Links', 'GET').then(function (cache) {
            if (!cache || !cache.Enabled) {
                status.textContent = ZooidShared.t.tr('StatusLinkCacheOff');
                return;
            }
            status.textContent = cache.Waiting
                ? ZooidShared.t.plural(cache.Files, 'StatusLinkCacheWaitingOne', 'StatusLinkCacheWaitingMany', cache.UsedFormatted, cache.LimitFormatted, cache.Location, cache.Waiting)
                : ZooidShared.t.plural(cache.Files, 'StatusLinkCacheOne', 'StatusLinkCacheMany', cache.UsedFormatted, cache.LimitFormatted, cache.Location);
        }).catch(function () {
            status.textContent = '';
        });
    }

    // clearLinkCache
    // Asks first, then deletes every file in the link cache.
    function clearLinkCache() {
        confirmDialog(ZooidShared.t.tr('ConfirmDeleteCachedFiles'), {
            title: ZooidShared.t.tr('ButtonDeleteCachedFiles'),
            confirmText: ZooidShared.t.tr('Delete'),
            destructive: true
        }).then(function (confirmed) {
            if (!confirmed) return;
            apiRequest('Cache/Links/Clear', 'POST').then(loadLinkCacheStatus).catch(loadLinkCacheStatus);
        });
    }

    // reflectLinkCacheActions
    // Shows Delete cached files above the Content Save Bar while content sync is on, as its options are.
    function reflectLinkCacheActions() {
        setVisible('linkCacheActions', getChecked('chkEnableContentSync'));
    }

    function saveContentSettings() {
        return saveSection(function (config) {
            config.EnableContentSync = getChecked('chkEnableContentSync');
            config.DetectUpdatedFiles = getChecked('chkDetectUpdatedFiles');
            config.MirrorSyncedCollections = getChecked('chkMirrorSyncedCollections');
            config.IncludeCompanionFiles = getChecked('chkIncludeCompanionFiles');
            config.TakeLinkImagesFromSource = getChecked('chkTakeLinkImagesFromSource');
            config.StreamLinksDirectly = getChecked('chkStreamLinksDirectly');
            config.LinkCompatibility = getValue('selLinkCompatibility', 'Disabled');
            // An empty or unreadable field keeps the saved number, and a fraction of a gigabyte rounds
            // up to one. A fixed amount of 0 uses all available space.
            var streams = linkStreamGrid();
            var most = streams ? streams.getValue() : {};
            if (most.all) config.LinkMaxStreamsTotal = wholeIn(most.all.most, 0, 1000, 0);
            (config.Servers || []).forEach(function (server) {
                var row = most['server:' + server.Key];
                if (row) server.LinkTakeMaxStreams = wholeIn(row.most, 0, 1000, 0);
            });
            config.LinkCacheSizing = getValue('selLinkCacheSizing', 'Off');
            var cacheSize = parseFloat(getValue('txtLinkCacheSizeGb'));
            if (!isNaN(cacheSize)) {
                config.LinkCacheSizeGb = cacheSize > 0 ? Math.max(1, Math.floor(cacheSize)) : 0;
            }
            config.LinkCachePercent = Math.min(100, Math.max(1, getIntValue('txtLinkCachePercent', 50)));
            config.LinkCacheRetentionDays = Math.max(0, getIntValue('txtLinkCacheRetentionDays', 30));
            config.LinkCachePreCacheEpisodes = Math.max(0, getIntValue('txtLinkCachePreCacheEpisodes', 2));
            config.LinkCacheRemovalOrder = getValue('selLinkCacheRemovalOrder', 'LastPlayed');
            Object.assign(config, poolSettingsOf({
                share: getValue('txtPoolSharePercent'),
                holders: getValue('txtHoldersPerTitle'),
                files: getValue('txtPoolFilesPerRun'),
                size: getValue('txtPoolGbPerRun'),
                speed: getValue('txtPoolFillSpeedMbps'),
                data: getValue('txtMonthlyDataGb')
            }));
            var approvals = approvalGrid();
            var modes = approvals ? approvals.getValue() : {};
            Object.keys(modes).forEach(function (name) { config[name] = modes[name].mode; });
            config.EnableRecyclingBin = getChecked('chkEnableRecyclingBin');
            config.RecyclingBinRetentionDays = getIntValue('txtRecyclingBinRetentionDays', 7);
            config.RemoveEmptyFoldersOnDelete = getChecked('chkRemoveEmptyFolders');
            config.MaxConcurrentDownloads = getIntValue('txtMaxConcurrentDownloads', 2);
            var folders = contentFolders();
            if (folders.RecyclingBinPath) config.RecyclingBinPath = folders.RecyclingBinPath.getValue() || '';
            if (folders.LinkCachePath) config.LinkCachePath = folders.LinkCachePath.getValue() || '';
            if (folders.TempDownloadPath) config.TempDownloadPath = folders.TempDownloadPath.getValue() || null;
            config.MinimumFreeDiskSpaceGb = getIntValue('txtMinFreeDiskSpace', 10);
        }).then(loadLinkCacheStatus);
    }

    function loadMetadataSettings(config) {
        setChecked('chkEnableMetadataSync', config.EnableMetadataSync || false);
        setChecked('chkMetadataSyncMetadata', config.MetadataSyncMetadata !== false);
        setChecked('chkMetadataSyncGenres', config.MetadataSyncGenres !== false);
        setChecked('chkMetadataSyncTags', config.MetadataSyncTags !== false);
        setChecked('chkMetadataSyncStudios', config.MetadataSyncStudios !== false);
        setChecked('chkMetadataSyncPeople', config.MetadataSyncPeople === true);
        setChecked('chkMetadataSyncImages', config.MetadataSyncImages !== false);
        setChecked('chkMetadataSyncFolderItems', config.MetadataSyncFolderItems === true);
        setChecked('chkMetadataSyncProvider', config.MetadataSyncProvider !== false);
        setChecked('chkMetadataSyncSegmentProvider', config.MetadataSyncSegmentProvider === true);
        setChecked('chkMetadataSyncReplaceSegments', config.MetadataSyncReplaceSegments === true);
        setChecked('chkMetadataSyncRemoveSegments', config.MetadataSyncRemoveSegments === true);
        setChecked('chkMetadataSyncConsolidateIntros', config.MetadataSyncConsolidateIntros === true);
        setChecked('chkMetadataSyncConsolidateOutros', config.MetadataSyncConsolidateOutros === true);
        setChecked('chkMetadataSyncConsolidateOtherSegments', config.MetadataSyncConsolidateOtherSegments === true);
        setValue('selMetadataSyncPrecedence', config.MetadataSyncPrecedence || 'Newest');
    }

    function saveMetadataSettings() {
        return saveSection(function (config) {
            config.EnableMetadataSync = getChecked('chkEnableMetadataSync');
            config.MetadataSyncMetadata = getChecked('chkMetadataSyncMetadata');
            config.MetadataSyncGenres = getChecked('chkMetadataSyncGenres');
            config.MetadataSyncTags = getChecked('chkMetadataSyncTags');
            config.MetadataSyncStudios = getChecked('chkMetadataSyncStudios');
            config.MetadataSyncPeople = getChecked('chkMetadataSyncPeople');
            config.MetadataSyncImages = getChecked('chkMetadataSyncImages');
            config.MetadataSyncFolderItems = getChecked('chkMetadataSyncFolderItems');
            config.MetadataSyncProvider = getChecked('chkMetadataSyncProvider');
            config.MetadataSyncSegmentProvider = getChecked('chkMetadataSyncSegmentProvider');
            config.MetadataSyncReplaceSegments = getChecked('chkMetadataSyncReplaceSegments');
            config.MetadataSyncRemoveSegments = getChecked('chkMetadataSyncRemoveSegments');
            config.MetadataSyncConsolidateIntros = getChecked('chkMetadataSyncConsolidateIntros');
            config.MetadataSyncConsolidateOutros = getChecked('chkMetadataSyncConsolidateOutros');
            config.MetadataSyncConsolidateOtherSegments = getChecked('chkMetadataSyncConsolidateOtherSegments');
            config.MetadataSyncPrecedence = getValue('selMetadataSyncPrecedence') || 'Newest';
        });
    }

    function loadPeopleSettings(config) {
        setChecked('chkEnablePeopleSync', config.EnablePeopleSync === true);
        setChecked('chkPeopleSyncImages', config.PeopleSyncImages !== false);
        setChecked('chkPeopleSyncProvider', config.PeopleSyncProvider !== false);
        setValue('selPeopleSyncPrecedence', config.PeopleSyncPrecedence || 'Newest');
    }

    function savePeopleSettings() {
        return saveSection(function (config) {
            config.EnablePeopleSync = getChecked('chkEnablePeopleSync');
            config.PeopleSyncImages = getChecked('chkPeopleSyncImages');
            config.PeopleSyncProvider = getChecked('chkPeopleSyncProvider');
            config.PeopleSyncPrecedence = getValue('selPeopleSyncPrecedence') || 'Newest';
        });
    }

    function loadHistorySettings(config) {
        setChecked('chkEnableHistorySync', config.EnableHistorySync === true);
        setChecked('chkHistorySyncFavorites', config.HistorySyncFavorites === true);
    }

    function saveHistorySettings() {
        return saveSection(function (config) {
            config.EnableHistorySync = getChecked('chkEnableHistorySync');
            config.HistorySyncFavorites = getChecked('chkHistorySyncFavorites');
        });
    }

    // retryGrid
    // Builds the table of when changes are sent again, after no answer and after a refusal.
    //
    // Output
    // [object]: The table's handle, or null when the page has no place for it.
    function retryGrid() {
        var tr = function (key) { return ZooidShared.t.tr(key); };
        return kitField('retryTable', function () {
            return zooidModule.createMatrixGrid({
                label: tr('HeaderChangeRetries'),
                rowHeader: tr('ColumnSetting'),
                columns: [
                    { key: 'silent', label: tr('ColumnNoAnswer'), type: 'number', step: 1 },
                    { key: 'refused', label: tr('ColumnRefused'), type: 'number', step: 1 }
                ],
                rows: [
                    { key: 'first', label: tr('LabelFirstWait'), hint: tr('HintNoAnswerDoubles'), cells: { silent: { min: 5, max: 3600, unit: tr('UnitSec') }, refused: { min: 1, max: 1440, unit: tr('UnitMin') } } },
                    { key: 'longest', label: tr('LabelLongestWait'), cells: { silent: { min: 1, max: 1440, unit: tr('UnitMin') }, refused: { type: 'static' } } },
                    { key: 'tries', label: tr('LabelMaxTries'), hint: tr('Hint0RetriesForever'), cells: { silent: { min: 0, max: 1000 }, refused: { min: 0, max: 1000 } } }
                ]
            });
        });
    }

    function loadProcessingSettings(config) {
        setValue('txtHintDebounceSeconds', config.HintDebounceSeconds || 60);
        var retries = retryGrid();
        if (retries) {
            retries.setValue({
                first: { silent: config.HintRetrySeconds || 30, refused: config.HintRefusedRetryMinutes || 15 },
                longest: { silent: config.HintRetryMaxMinutes || 60, refused: ZooidShared.t.tr('StorageType.Fixed') },
                tries: { silent: config.HintMaxRetries || 0, refused: config.HintRefusedMaxRetries || 0 }
            });
        }
        setValue('txtRefreshParallelism', config.RefreshParallelism || 8);
        setValue('txtFullScanIntervalHours', config.FullScanIntervalHours == null ? 24 : config.FullScanIntervalHours);
        setChecked('chkDeepImageVerification', config.DeepImageVerification === true);
        setValue('txtMaxRetryCount', config.MaxRetryCount || 3);

        // Changes are only sent to Push and Sync servers, so their timing shows only when one exists.
        var sends = (config.Servers || []).some(function (s) {
            return s.IsEnabled !== false && zooidModule.pushes(s);
        });
        setVisible('hintSettings', sends);
    }

    function saveProcessingSettings() {
        return saveSection(function (config) {
            config.HintDebounceSeconds = Math.min(3600, Math.max(1, getIntValue('txtHintDebounceSeconds', 60)));
            var retries = retryGrid();
            if (retries) {
                var waits = retries.getValue();
                config.HintRetrySeconds = wholeIn(waits.first.silent, 5, 3600, 30);
                config.HintRetryMaxMinutes = wholeIn(waits.longest.silent, 1, 1440, 60);
                config.HintMaxRetries = wholeIn(waits.tries.silent, 0, 1000, 0);
                config.HintRefusedRetryMinutes = wholeIn(waits.first.refused, 1, 1440, 15);
                config.HintRefusedMaxRetries = wholeIn(waits.tries.refused, 0, 1000, 0);
            }
            config.RefreshParallelism = Math.min(16, Math.max(1, getIntValue('txtRefreshParallelism', 8)));
            config.FullScanIntervalHours = Math.min(720, Math.max(0, getIntValue('txtFullScanIntervalHours', 24)));
            config.DeepImageVerification = getChecked('chkDeepImageVerification');
            config.MaxRetryCount = Math.min(10, Math.max(1, getIntValue('txtMaxRetryCount', 3)));
        });
    }

    // The This server fields, built once on the first load.
    var thisServer = null;

    // Each section's Save Bar, by the id of the content it ends.
    var barsBySection = {};

    // buildThisServer
    // Builds This server's fields: the fingerprint, the role, its addresses, the Plays as user, and the manager.
    //
    // Output
    // [object]: The fields.
    function buildThisServer() {
        var tr = function (key) { return ZooidShared.t.tr(key); };
        var host = getEl('thisServerFields');
        var bar = function () { if (barsBySection.thisServerContent) saveBars.markDirty(barsBySection.thisServerContent); };
        var fields = {
            fingerprint: zooidModule.createCopyField({ label: tr('LabelFingerprint') }),
            role: zooidModule.createSelectField({ label: tr('LabelRole'), help: tr('HelpRole'), options: [{ value: 'Server', text: tr('TabServer') }, { value: 'Depot', text: tr('RoleDepot') }] }),
            ownUrls: zooidModule.createStringList({ reorder: true, placeholder: 'https://jellyfin.example.com', inputLabel: tr('LabelServerUrls'), emptyText: tr('EmptyServerUrls'), onChange: bar }),
            playsAs: zooidModule.createUserSelector({ includeEmptyOption: true, emptyLabel: tr('None'), fetchUsers: function () { return ApiClient.fetch({ url: ApiClient.getUrl('Users'), type: 'GET', dataType: 'json' }); }, onChange: bar }),
            manager: zooidModule.createSelectField({ label: tr('LabelManager'), help: tr('HelpManager'), options: [] }),
            offered: zooidModule.createCheckboxList({
                fetchItems: function () {
                    return ApiClient.fetch({ url: ApiClient.getUrl('Library/VirtualFolders'), type: 'GET', dataType: 'json' }).then(function (folders) {
                        return (folders || []).map(function (f) { return { Id: f.ItemId, Name: f.Name, Locations: f.Locations || [] }; });
                    });
                },
                idKey: 'Id',
                searchKeys: ['Name'],
                placeholder: tr('PlaceholderSearchLibraries'),
                emptyMessage: tr('EmptyLibraries'),
                renderRow: function (lib) { return { label: lib.Name, sublabel: (lib.Locations || []).join(', ') }; },
                onChange: bar
            })
        };
        var labeled = zooidModule.labeled;
        host.appendChild(labeled(tr('LabelFingerprint'), fields.fingerprint.element, tr('HelpFingerprint')));
        host.appendChild(fields.role.element);
        host.appendChild(labeled(tr('LabelServerUrls'), fields.ownUrls.element, tr('HelpServerUrls')));
        host.appendChild(labeled(tr('LabelPlaysAs'), fields.playsAs.element, tr('HelpPlaysAs')));
        host.appendChild(fields.manager.element);
        host.appendChild(labeled(tr('LabelDefaultOfferedLibraries'), fields.offered.element, tr('HelpDefaultOfferedLibraries')));
        return fields;
    }

    // loadThisServer
    // Fills This server's fields from the config, and its fingerprint from the Connections route.
    function loadThisServer(config) {
        if (!getEl('thisServerFields')) return;
        if (!thisServer) thisServer = buildThisServer();
        var tr = function (key) { return ZooidShared.t.tr(key); };
        var role = config.Role === 'Depot' ? 'Depot' : 'Server';
        thisServer.role.setValue(role);
        thisServer.ownUrls.setValue(config.OwnUrls || []);
        thisServer.playsAs.ready.then(function () { thisServer.playsAs.setValue(config.PlaysAsUserId || ''); saveBars.clean(); });
        var connected = (config.Servers || []).filter(function (s) { return s && s.Identity && s.Identity.Accepted; });
        thisServer.manager.setOptions([{ value: '', text: tr('None') }].concat(connected.map(function (s) {
            return { value: s.Identity.ServerId, text: ZooidShared.serverDisplayName(s) };
        })), config.ManagerServerId || '');
        apiRequest('Connections', 'GET').then(function (overview) {
            thisServer.fingerprint.setValue((overview && overview.Fingerprint) || '');
        }).catch(function () { return null; });
        Promise.resolve(thisServer.offered.ready).then(function () {
            thisServer.offered.setValue(config.DefaultOfferedLibraryIds || []);
            saveBars.clean();
        }).catch(function () { return null; });
    }

    function saveThisServer() {
        if (!thisServer) return Promise.resolve();
        var values = {
            Role: thisServer.role.getValue() || 'Server',
            OwnUrls: thisServer.ownUrls.getValue(),
            PlaysAsUserId: thisServer.playsAs.getValue() || '',
            ManagerServerId: thisServer.manager.getValue() || '',
            DefaultOfferedLibraryIds: thisServer.offered.getValue()
        };
        return saveSection(function (config) {
            Object.keys(values).forEach(function (field) { config[field] = values[field]; });
        });
    }

    function loadConfig() {
        ZooidShared.getConfig().then(function(config) {
            currentConfig = config;

            loadThisServer(config);
            loadContentSettings(config);
            loadConversionSettings(config);
            loadBandwidthSettings(config);
            loadMetadataSettings(config);
            loadPeopleSettings(config);
            loadHistorySettings(config);
            loadProcessingSettings(config);

            // A sync type's options only show while it is on.
            [['chkEnableContentSync', 'contentSyncOptions'],
                ['chkEnableMetadataSync', 'metadataSyncOptions'], ['chkEnablePeopleSync', 'peopleSyncOptions'],
                ['chkEnableHistorySync', 'historySyncOptions'], ['chkConvertDownloads', 'convertDownloadsOptions'],
                ['chkMetadataSyncSegmentProvider', 'segmentProviderOptions']].forEach(function (pair) {
                ZooidShared.bindReveal(pair[0], pair[1]);
            });
            reflectLinkCacheActions();
            paintSwitchTiles();
            saveBars.clean();
        }).catch(function() {
            ZooidShared.setStatus('settingsStatus', ZooidShared.t.tr('ErrorLoadSettings'), true, { timeout: 0 });
        });
    }

    // bindPage
    // Wires the page's buttons and controls. Stolon calls it once, the first time the page shows.
    // The handles that color each sync type's tile by its switch, made on the first load.
    var tileSwitches = null;

    // paintSwitchTiles
    // Colors each sync type's tile by its switch, green while the type is on and gray while it is off, and follows
    // the switch as it changes. A load sets the switches in code, so it paints them again. Sections with no switch
    // keep the accent.
    function paintSwitchTiles() {
        Object.keys(bigChecks).forEach(function (id) { bigChecks[id].setValue(getEl(id).checked); });
        if (tileSwitches) {
            tileSwitches.forEach(function (handle) { handle.refresh(); });
            return;
        }
        tileSwitches = [];
        ['chkEnableContentSync', 'chkEnableMetadataSync', 'chkEnablePeopleSync', 'chkEnableHistorySync'].forEach(function (id) {
            var box = getEl(id);
            var section = box && box.closest('.stolon-collapsible-section');
            if (section) tileSwitches.push(zooidModule.bindTileToSwitch(section, box));
        });
    }

    // Each sync type's master switch, and the one for converting, is a large checkbox, built over the plain one in the page so its id stays.
    var bigChecks = {};
    function buildBigChecks() {
        ['chkEnableContentSync', 'chkEnableMetadataSync', 'chkEnablePeopleSync', 'chkEnableHistorySync', 'chkConvertDownloads'].forEach(function (id) {
            var input = getEl(id);
            var container = input && input.closest('.checkboxContainer');
            if (!container) return;
            var label = container.querySelector('.checkboxLabel');
            var help = container.querySelector('.fieldDescription');
            var big = zooidModule.createCheckbox({
                size: 'large',
                id: id,
                label: label ? ZooidShared.t.tr(label.getAttribute('data-str')) : '',
                description: help ? ZooidShared.t.tr(help.getAttribute('data-str')) : ''
            });
            var row = document.createElement('div');
            row.className = 'stolon-check-tiles';
            row.appendChild(big.element);
            container.parentNode.replaceChild(row, container);
            bigChecks[id] = big;
        });
    }

    function bindPage() {
        buildBigChecks();
        ZooidShared.initCollapsibles();

        // Each section ends in its own Save Bar.
        [
            ['thisServerContent', saveThisServer, 'ToastThisServerSaved', 'ErrorThisServerSave'],
            ['bandwidthConfigContent', saveBandwidthSettings, 'ToastBandwidthSaved', 'ErrorSaveBandwidth'],
            ['processingConfigContent', saveProcessingSettings, 'ToastProcessingSettingsSaved', 'ErrorSaveProcessingSettings'],
            ['contentSyncSettingsContent', saveContentSettings, 'ToastContentSettingsSaved', 'ErrorSaveContentSettings'],
            ['conversionSettingsContent', saveConversionSettings, 'ToastConversionSettingsSaved', 'ErrorSaveConversionSettings'],
            ['metadataSyncSettingsContent', saveMetadataSettings, 'ToastMetadataSettingsSaved', 'ErrorSaveMetadataSettings'],
            ['peopleSyncSettingsContent', savePeopleSettings, 'ToastPeopleSettingsSaved', 'ErrorSavePeopleSettings'],
            ['historySyncSettingsContent', saveHistorySettings, 'ToastHistorySettingsSaved', 'ErrorSaveHistorySettings']
        ].forEach(function (section) {
            barsBySection[section[0]] = saveBars.add(getEl(section[0]), {
                savedText: ZooidShared.t.tr(section[2]),
                failedText: ZooidShared.t.tr(section[3]),
                onSave: section[1],
                // Fields in a closed or hidden part keep their stored values, so Save never stops on them.
                form: null
            });
        });
        bindClick('btnClearLinkCache', clearLinkCache);
        var contentSync = getEl('chkEnableContentSync');
        if (contentSync) contentSync.addEventListener('change', reflectLinkCacheActions);
    }
}
