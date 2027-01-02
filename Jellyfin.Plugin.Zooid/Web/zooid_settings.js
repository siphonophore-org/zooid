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

// What each profile of converted downloads is, shown under the choice.
var PROFILE_HELP = {
    Original: 'HelpProfileOriginal',
    Compatible: 'HelpProfileCompatible',
    Modern: 'HelpProfileModern',
    Advanced: 'HelpProfileAdvanced',
    Custom: 'HelpProfileCustom'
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

    function loadContentSettings(config) {
        setChecked('chkEnableContentSync', config.EnableContentSync || false);
        setChecked('chkDetectUpdatedFiles', config.DetectUpdatedFiles !== false);
        setChecked('chkMirrorSyncedCollections', config.MirrorSyncedCollections !== false);
        setChecked('chkIncludeCompanionFiles', config.IncludeCompanionFiles || false);
        setChecked('chkTakeLinkImagesFromSource', config.TakeLinkImagesFromSource !== false);
        setChecked('chkStreamLinksDirectly', config.StreamLinksDirectly !== false);
        setValue('selLinkCompatibility', config.LinkCompatibility || 'Disabled');
        setValue('txtLinkMaxStreamsTotal', config.LinkMaxStreamsTotal || 0);

        // One row per server this one links to: a server it pulls from with a library kept as links.
        var takeRows = getEl('linkTakeRows');
        if (takeRows) {
            takeRows.innerHTML = ((config && config.Servers) || []).filter(function (server) {
                return server.IsEnabled !== false && zooidModule.pulls(server) && (server.LibraryMappings || []).some(function (m) { return m.IsEnabled !== false && zooidModule.isLink(m); });
            }).map(function (server) {
                return '<div class="zooid-form-row" data-server-key="' + escapeHtml(server.Key) + '">' +
                    '<span class="zooid-form-label"><span>' + escapeHtml(ZooidShared.t.format('LabelLinksFromServer', ZooidShared.serverDisplayName(server))) + '</span><span class="zooid-form-hint">' + escapeHtml(ZooidShared.t.tr('HintLinksTakenAtOnce')) + '</span></span>' +
                    '<span class="zooid-form-cell"><input is="emby-input" type="number" min="0" max="1000" class="zooid-form-input zooid-link-take" value="' + escapeHtml(String(server.LinkTakeMaxStreams || 0)) + '" /></span>' +
                '</div>';
            }).join('');
        }

        setValue('selLinkCacheSizing', config.LinkCacheSizing || 'Off');
        setValue('txtLinkCacheSizeGb', config.LinkCacheSizeGb || 0);
        setValue('txtLinkCachePercent', config.LinkCachePercent || 50);
        setValue('txtLinkCachePath', config.LinkCachePath || '');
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
        setValue('selDownloadNewContentMode', config.DownloadNewContentMode || 'Enabled');
        setValue('selReplaceExistingContentMode', config.ReplaceExistingContentMode || 'Enabled');
        setValue('selMissingContent', config.MissingContentAction || 'Keep');
        setChecked('chkEnableRecyclingBin', config.EnableRecyclingBin || false);
        setValue('txtRecyclingBinPath', config.RecyclingBinPath || '');
        setValue('txtRecyclingBinRetentionDays', config.RecyclingBinRetentionDays || 7);
        setChecked('chkRemoveEmptyFolders', config.RemoveEmptyFoldersOnDelete || false);
        setValue('txtMaxConcurrentDownloads', config.MaxConcurrentDownloads || 2);
        setValue('txtTempDownloadPath', config.TempDownloadPath || '');
        setValue('txtMinFreeDiskSpace', config.MinimumFreeDiskSpaceGb == null ? 10 : config.MinimumFreeDiskSpaceGb);
        loadConversionSettings(config);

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
        setValue('selConversionProfile', config.ConversionProfile || 'Original');
        setValue('selConversionUse', config.ConversionUse || 'Downloads');
        setValue('selSourceSizePreference', config.SourceSizePreference || 'Any');
        setValue('selConversionVideoCodec', config.ConversionVideoCodec || 'Hevc');
        setValue('selConversionContainer', config.ConversionContainer || 'Mp4');
        setValue('selConversionHdr', config.ConversionHdr || 'KeepSimple');
        setValue('selConversionAudioCodec', config.ConversionAudioCodec || 'Aac');
        setValue('selConversionMaxChannels', config.ConversionMaxChannels || 0);
        setValue('selConversionMaxHeight', config.ConversionMaxHeight || 0);
        setValue('txtConversionMaxBitrateMbps', config.ConversionMaxBitrateMbps || 0);
        setValue('selConversionMusicFormat', config.ConversionMusicFormat || 'Original');
        setValue('txtConversionMusicBitrateKbps', config.ConversionMusicBitrateKbps || 256);
        setChecked('chkConvertDownloads', config.ConvertDownloads === true);
        setValue('txtConvertMaxStreams', config.ConvertMaxStreams === undefined ? 2 : config.ConvertMaxStreams);
        setValue('txtConvertedStorageGb', config.ConvertedStorageGb || 100);

        var reflect = function () {
            var profile = getValue('selConversionProfile', 'Original');
            var music = getValue('selConversionMusicFormat', 'Original');
            setVisible('conversionLimits', profile !== 'Original');
            setVisible('conversionCustom', profile === 'Custom');
            setVisible('conversionMusicBitrateRow', music !== 'Original' && music !== 'Flac');
            var help = getEl('conversionProfileHelp');
            if (help) help.textContent = ZooidShared.t.tr(PROFILE_HELP[profile]);
        };
        ['selConversionProfile', 'selConversionMusicFormat'].forEach(function (id) {
            var field = getEl(id);
            if (!field || field.dataset.bound) return;
            field.dataset.bound = '1';
            field.addEventListener('change', reflect);
        });
        reflect();
        loadConverters();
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

    // readConversionSettings
    // Writes both sides of converted downloads into the config being saved.
    //
    // Inputs
    // config [object]: The config to change.
    function readConversionSettings(config) {
        config.ConversionProfile = getValue('selConversionProfile', 'Original');
        config.ConversionUse = getValue('selConversionUse', 'Downloads');
        config.SourceSizePreference = getValue('selSourceSizePreference', 'Any');
        config.ConversionVideoCodec = getValue('selConversionVideoCodec', 'Hevc');
        config.ConversionContainer = getValue('selConversionContainer', 'Mp4');
        config.ConversionHdr = getValue('selConversionHdr', 'KeepSimple');
        config.ConversionAudioCodec = getValue('selConversionAudioCodec', 'Aac');
        config.ConversionMaxChannels = wholeIn(getValue('selConversionMaxChannels'), 0, 8, 0);
        config.ConversionMaxHeight = wholeIn(getValue('selConversionMaxHeight'), 0, 4320, 0);
        config.ConversionMaxBitrateMbps = wholeIn(getValue('txtConversionMaxBitrateMbps'), 0, 1000, 0);
        config.ConversionMusicFormat = getValue('selConversionMusicFormat', 'Original');
        config.ConversionMusicBitrateKbps = wholeIn(getValue('txtConversionMusicBitrateKbps'), 64, 512, 256);
        config.ConvertDownloads = getChecked('chkConvertDownloads');
        config.ConvertMaxStreams = wholeIn(getValue('txtConvertMaxStreams'), 0, 20, 2);
        config.ConvertedStorageGb = wholeIn(getValue('txtConvertedStorageGb'), 1, 100000, 100);
    }

    // scheduleHours
    // Builds the scheduled hours, once, as Stolon's Time Range Field in whole hours. A window may run past
    // midnight, and equal times run all day. Each time box goes in its own column, under the speed it applies
    // to, and the field's message goes under the row's hint.
    //
    // Output
    // [object]: The field's handle, or null when the page has no place for it.
    var hoursField = null;
    function scheduleHours() {
        if (hoursField) return hoursField;
        var host = getEl('scheduleHours');
        if (!host) return null;
        hoursField = zooidModule.createTimeRangeField({
            step: 60,
            allowOvernight: true,
            onChange: function () { host.dispatchEvent(new Event('change', { bubbles: true })); }
        });
        var slots = host.querySelectorAll('.zooid-hours-slot');
        var boxes = hoursField.element.querySelectorAll('.stolon-adorned');
        if (slots.length === 2 && boxes.length === 2) {
            slots[0].appendChild(boxes[0]);
            slots[1].appendChild(boxes[1]);
            var message = hoursField.element.querySelector('.stolon-field-message');
            var label = host.querySelector('.zooid-form-label');
            if (message && label) label.appendChild(message);
        } else {
            host.appendChild(hoursField.element);
        }
        return hoursField;
    }

    function loadBandwidthSettings(config) {
        setValue('txtMaxDownloadSpeed', config.MaxDownloadSpeed || 0);
        setChecked('chkEnableBandwidthScheduling', config.EnableBandwidthScheduling || false);
        var hours = scheduleHours();
        if (hours) hours.setValue({ start: zooidModule.fromHours(config.ScheduledStartHour || 0), end: zooidModule.fromHours(config.ScheduledEndHour == null ? 6 : config.ScheduledEndHour) });
        setValue('txtScheduledDownloadSpeed', config.ScheduledDownloadSpeed || 0);

        var scheduleToggle = getEl('chkEnableBandwidthScheduling');
        var reflectSchedule = function () {
            var on = getChecked('chkEnableBandwidthScheduling');
            view.querySelectorAll('.zooid-schedule-row').forEach(function (row) { row.classList.toggle('stolon-hidden', !on); });
            var table = getEl('bandwidthTable');
            if (table) table.classList.toggle('zooid-no-schedule', !on);
        };
        if (scheduleToggle && !scheduleToggle.dataset.bound) {
            scheduleToggle.dataset.bound = '1';
            scheduleToggle.addEventListener('change', reflectSchedule);
        }
        reflectSchedule();
    }

    function saveBandwidthSettings() {
        return saveSection(function (config) {
            config.MaxDownloadSpeed = getIntValue('txtMaxDownloadSpeed', 0);
            config.EnableBandwidthScheduling = getChecked('chkEnableBandwidthScheduling');
            var hours = scheduleHours();
            var span = hours ? hours.getValue() : { start: '00:00', end: '06:00' };
            config.ScheduledStartHour = Math.floor(zooidModule.toHours(span.start) || 0);
            config.ScheduledEndHour = Math.floor(zooidModule.toHours(span.end) || 0);
            config.ScheduledDownloadSpeed = getIntValue('txtScheduledDownloadSpeed', 0);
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
            config.LinkMaxStreamsTotal = Math.max(0, getIntValue('txtLinkMaxStreamsTotal', 0));
            var takes = {};
            view.querySelectorAll('#linkTakeRows [data-server-key]').forEach(function (row) {
                takes[row.getAttribute('data-server-key')] = Math.max(0, parseInt(row.querySelector('.zooid-link-take').value, 10) || 0);
            });
            (config.Servers || []).forEach(function (server) {
                if (Object.prototype.hasOwnProperty.call(takes, server.Key)) server.LinkTakeMaxStreams = takes[server.Key];
            });
            config.LinkCacheSizing = getValue('selLinkCacheSizing', 'Off');
            var cacheSize = parseFloat(getValue('txtLinkCacheSizeGb'));
            if (!isNaN(cacheSize)) {
                config.LinkCacheSizeGb = cacheSize > 0 ? Math.max(1, Math.floor(cacheSize)) : 0;
            }
            config.LinkCachePercent = Math.min(100, Math.max(1, getIntValue('txtLinkCachePercent', 50)));
            config.LinkCachePath = getValue('txtLinkCachePath') || '';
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
            config.DownloadNewContentMode = getValue('selDownloadNewContentMode', 'Enabled');
            config.ReplaceExistingContentMode = getValue('selReplaceExistingContentMode', 'Enabled');
            var missing = getValue('selMissingContent', 'Keep');
            config.MissingContentAction = missing;
            config.EnableRecyclingBin = getChecked('chkEnableRecyclingBin');
            config.RecyclingBinPath = getValue('txtRecyclingBinPath');
            config.RecyclingBinRetentionDays = getIntValue('txtRecyclingBinRetentionDays', 7);
            config.RemoveEmptyFoldersOnDelete = getChecked('chkRemoveEmptyFolders');
            config.MaxConcurrentDownloads = getIntValue('txtMaxConcurrentDownloads', 2);
            config.TempDownloadPath = getValue('txtTempDownloadPath') || null;
            config.MinimumFreeDiskSpaceGb = getIntValue('txtMinFreeDiskSpace', 10);
            readConversionSettings(config);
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

    function loadProcessingSettings(config) {
        setValue('txtHintDebounceSeconds', config.HintDebounceSeconds || 60);
        setValue('txtHintRetrySeconds', config.HintRetrySeconds || 30);
        setValue('txtHintRetryMaxMinutes', config.HintRetryMaxMinutes || 60);
        setValue('txtHintMaxRetries', config.HintMaxRetries || 0);
        setValue('txtHintRefusedRetryMinutes', config.HintRefusedRetryMinutes || 15);
        setValue('txtHintRefusedMaxRetries', config.HintRefusedMaxRetries || 0);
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
            config.HintRetrySeconds = Math.min(3600, Math.max(5, getIntValue('txtHintRetrySeconds', 30)));
            config.HintRetryMaxMinutes = Math.min(1440, Math.max(1, getIntValue('txtHintRetryMaxMinutes', 60)));
            config.HintMaxRetries = Math.min(1000, Math.max(0, getIntValue('txtHintMaxRetries', 0)));
            config.HintRefusedRetryMinutes = Math.min(1440, Math.max(1, getIntValue('txtHintRefusedRetryMinutes', 15)));
            config.HintRefusedMaxRetries = Math.min(1000, Math.max(0, getIntValue('txtHintRefusedMaxRetries', 0)));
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
