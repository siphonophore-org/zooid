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
// fields [object]: The text of share, holders, speed, and data.
//
// Output
// [object]: PoolSharePercent, HoldersPerTitle, PoolFillSpeedMbps, and MonthlyDataGb.
export function poolSettingsOf(fields) {
    return {
        PoolSharePercent: poolShareOf(fields.share),
        HoldersPerTitle: wholeIn(fields.holders, 1, 5, 2),
        PoolFillSpeedMbps: wholeIn(fields.speed, 0, 100000, 0),
        MonthlyDataGb: wholeIn(fields.data, 0, 1000000, 0)
    };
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

    // The watched by all filter lists this server's own users.
    var watchedFilterUsers = [];

    function fetchWatchedFilterUsers() {
        return ApiClient.fetch({ url: ApiClient.getUrl('Users'), type: 'GET', dataType: 'json' }).then(function (users) {
            watchedFilterUsers = (users || []).map(function (u) { return { Id: u.Id, Name: u.Name }; });
        }).catch(function () {
            watchedFilterUsers = [];
        }).then(function () {
            renderWatchedFilterUsers(getCurrentWatchedFilterUserIds());
        });
    }

    // The Checkbox List that holds the users, or null before the first draw.
    var watchedFilterList = null;

    // getCurrentWatchedFilterUserIds
    // Reads the picked users from the list, or from the config while the list has none.
    //
    // Output
    // [string[]]: The picked user ids.
    function getCurrentWatchedFilterUserIds() {
        var rendered = collectWatchedFilterUsers();
        if (rendered.length > 0) {
            return rendered;
        }

        return (currentConfig && currentConfig.WatchedFilterUserIds) || [];
    }

    // renderWatchedFilterUsers
    // Draws this server's users as a Checkbox List.
    //
    // Inputs
    // selectedIds [string[]]: The users to draw as picked.
    function renderWatchedFilterUsers(selectedIds) {
        var container = view.querySelector('#watchedFilterUsersList');
        if (!container) return;

        if (watchedFilterList) watchedFilterList.destroy();
        container.innerHTML = '';

        watchedFilterList = zooidModule.createCheckboxList({
            items: watchedFilterUsers,
            idKey: 'Id',
            value: selectedIds || [],
            searchKeys: ['Name'],
            placeholder: ZooidShared.t.tr('PlaceholderSearchUsers'),
            emptyMessage: ZooidShared.t.tr('EmptyLocalUsers'),
            renderRow: function (user) {
                return { label: user.Name || '' };
            }
        });
        container.appendChild(watchedFilterList.element);
    }

    // collectWatchedFilterUsers
    // Reads the picked users that are on screen.
    //
    // Output
    // [string[]]: The picked ids of the users the list shows.
    function collectWatchedFilterUsers() {
        if (!watchedFilterList) return [];
        var shown = {};
        watchedFilterUsers.forEach(function (u) { shown[u.Id] = true; });
        return watchedFilterList.getValue().filter(function (id) { return shown[id]; });
    }

    function loadContentSettings(config) {
        setChecked('chkEnableContentSync', config.EnableContentSync || false);
        setChecked('chkDetectUpdatedFiles', config.DetectUpdatedFiles !== false);
        setChecked('chkMirrorSyncedCollections', config.MirrorSyncedCollections !== false);
        setChecked('chkIncludeCompanionFiles', config.IncludeCompanionFiles || false);
        setChecked('chkTakeLinkImagesFromSource', config.TakeLinkImagesFromSource !== false);
        setChecked('chkStreamLinksDirectly', config.StreamLinksDirectly !== false);
        setValue('txtLinkMaxStreamsTotal', config.LinkMaxStreamsTotal || 0);

        // One row per server this one links to: a server it pulls from with a library kept as links.
        var takeRows = getEl('linkTakeRows');
        if (takeRows) {
            takeRows.innerHTML = ((config && config.Servers) || []).filter(function (server) {
                var pulls = server.Mode === 'Pull' || server.Mode === 'Sync' || server.Mode === 0 || server.Mode === 2;
                return server.IsEnabled !== false && pulls && (server.LibraryMappings || []).some(function (m) { return m.IsEnabled !== false && (m.StorageMode === 'Link' || m.StorageMode === 1); });
            }).map(function (server) {
                return '<div class="zooid-form-row" data-server-key="' + escapeHtml(server.Key) + '">' +
                    '<span class="zooid-form-label"><span>' + escapeHtml(ZooidShared.t.format('LabelLinksFromServer', ZooidShared.serverDisplayName(server))) + '</span><span class="zooid-form-hint">' + escapeHtml(ZooidShared.t.tr('HintLinksTakenAtOnce')) + '</span></span>' +
                    '<span class="zooid-form-cell"><input is="emby-input" type="number" min="0" max="1000" class="zooid-form-input zooid-link-take" value="' + escapeHtml(String(server.LinkTakeMaxStreams || 0)) + '" /></span>' +
                '</div>';
            }).join('');
        }

        setValue('selLinkCacheSizing', config.LinkCacheSizing || (config.LinkCacheSizeGb > 0 ? 'Fixed' : 'Off'));
        setValue('txtLinkCacheSizeGb', config.LinkCacheSizeGb || 0);
        setValue('txtLinkCachePercent', config.LinkCachePercent || 50);
        setValue('txtLinkCachePath', config.LinkCachePath || '');
        setValue('txtLinkCacheRetentionDays', config.LinkCacheRetentionDays == null ? 30 : config.LinkCacheRetentionDays);
        setValue('txtLinkCachePreCacheEpisodes', config.LinkCachePreCacheEpisodes == null ? 2 : config.LinkCachePreCacheEpisodes);
        setValue('selLinkCacheRemovalOrder', config.LinkCacheRemovalOrder || 'LastPlayed');
        setValue('txtPoolSharePercent', config.PoolSharePercent || 0);
        setValue('txtHoldersPerTitle', config.HoldersPerTitle || 2);
        setValue('txtPoolFillSpeedMbps', config.PoolFillSpeedMbps || 0);
        setValue('txtMonthlyDataGb', config.MonthlyDataGb || 0);
        loadLinkCacheStatus();
        renderWatchedFilterUsers(config.WatchedFilterUserIds || []);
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
        apiRequest('LinkCache', 'GET').then(function (cache) {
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
            apiRequest('LinkCache/Clear', 'POST').then(loadLinkCacheStatus).catch(loadLinkCacheStatus);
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
                speed: getValue('txtPoolFillSpeedMbps'),
                data: getValue('txtMonthlyDataGb')
            }));
            // Only the users on screen can be judged. A saved id whose server did not answer this time is
            // kept as it was, so a failed user list never clears the filter and lets watched files back in.
            var shown = {};
            watchedFilterUsers.forEach(function (u) { shown[u.Id] = true; });
            var unseen = (config.WatchedFilterUserIds || []).filter(function (id) { return !shown[id]; });
            config.WatchedFilterUserIds = collectWatchedFilterUsers().concat(unseen);
            // Skipping is on exactly while users are picked.
            config.SkipWatchedByAllUsers = config.WatchedFilterUserIds.length > 0;
            config.DownloadNewContentMode = getValue('selDownloadNewContentMode', 'Enabled');
            config.ReplaceExistingContentMode = getValue('selReplaceExistingContentMode', 'Enabled');
            var missing = getValue('selMissingContent', 'Keep');
            config.MissingContentAction = missing;
            // The older field is kept matching, so an earlier value left in it is never read back.
            config.DeleteMissingContentMode = missing === 'Delete' ? 'Enabled' : missing === 'DeleteAfterApproval' ? 'RequireApproval' : 'Disabled';
            config.EnableRecyclingBin = getChecked('chkEnableRecyclingBin');
            config.RecyclingBinPath = getValue('txtRecyclingBinPath');
            config.RecyclingBinRetentionDays = getIntValue('txtRecyclingBinRetentionDays', 7);
            config.RemoveEmptyFoldersOnDelete = getChecked('chkRemoveEmptyFolders');
            config.MaxConcurrentDownloads = getIntValue('txtMaxConcurrentDownloads', 2);
            config.TempDownloadPath = getValue('txtTempDownloadPath') || null;
            config.MinimumFreeDiskSpaceGb = getIntValue('txtMinFreeDiskSpace', 10);
        }).then(loadLinkCacheStatus);
    }

    // A choice is saved by name and may be read back by name or by number.
    var PRECEDENCE = ['Newest', 'Rank'];

    function choiceOf(value, names) {
        if (typeof value === 'number') return names[value] || names[0];
        return names.indexOf(value) >= 0 ? value : names[0];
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
        setValue('selMetadataSyncPrecedence', choiceOf(config.MetadataSyncPrecedence, PRECEDENCE));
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
        setValue('selPeopleSyncPrecedence', choiceOf(config.PeopleSyncPrecedence, PRECEDENCE));
    }

    function savePeopleSettings() {
        return saveSection(function (config) {
            config.EnablePeopleSync = getChecked('chkEnablePeopleSync');
            config.PeopleSyncImages = getChecked('chkPeopleSyncImages');
            config.PeopleSyncProvider = getChecked('chkPeopleSyncProvider');
            config.PeopleSyncPrecedence = getValue('selPeopleSyncPrecedence') || 'Newest';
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
            return s.IsEnabled !== false && (s.Mode === 'Push' || s.Mode === 'Sync' || s.Mode === 1 || s.Mode === 2);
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
            manager: zooidModule.createSelectField({ label: tr('LabelManager'), help: tr('HelpManager'), options: [] })
        };
        function labeled(label, control, text) {
            var wrap = document.createElement('div');
            wrap.className = 'inputContainer';
            var head = document.createElement('label');
            head.className = 'inputLabel';
            head.textContent = label;
            var note = document.createElement('div');
            note.className = 'fieldDescription';
            note.textContent = text;
            wrap.appendChild(head);
            wrap.appendChild(control);
            wrap.appendChild(note);
            return wrap;
        }
        host.appendChild(labeled(tr('LabelFingerprint'), fields.fingerprint.element, tr('HelpFingerprint')));
        host.appendChild(fields.role.element);
        host.appendChild(labeled(tr('LabelServerUrls'), fields.ownUrls.element, tr('HelpServerUrls')));
        host.appendChild(labeled(tr('LabelPlaysAs'), fields.playsAs.element, tr('HelpPlaysAs')));
        host.appendChild(fields.manager.element);
        return fields;
    }

    // loadThisServer
    // Fills This server's fields from the config, and its fingerprint from the Connections route.
    function loadThisServer(config) {
        if (!getEl('thisServerFields')) return;
        if (!thisServer) thisServer = buildThisServer();
        var tr = function (key) { return ZooidShared.t.tr(key); };
        var role = config.Role === 1 || config.Role === 'Depot' ? 'Depot' : 'Server';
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
    }

    function saveThisServer() {
        if (!thisServer) return Promise.resolve();
        var values = {
            Role: thisServer.role.getValue() || 'Server',
            OwnUrls: thisServer.ownUrls.getValue(),
            PlaysAsUserId: thisServer.playsAs.getValue() || '',
            ManagerServerId: thisServer.manager.getValue() || ''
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
            loadProcessingSettings(config);

            // A sync type's options only show while it is on.
            [['chkEnableContentSync', 'contentSyncOptions'],
                ['chkEnableMetadataSync', 'metadataSyncOptions'], ['chkEnablePeopleSync', 'peopleSyncOptions'],
                ['chkMetadataSyncSegmentProvider', 'segmentProviderOptions']].forEach(function (pair) {
                ZooidShared.bindReveal(pair[0], pair[1]);
            });
            reflectLinkCacheActions();
            paintSwitchTiles();
            fetchWatchedFilterUsers();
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
        if (tileSwitches) {
            tileSwitches.forEach(function (handle) { handle.refresh(); });
            return;
        }
        tileSwitches = [];
        ['chkEnableContentSync', 'chkEnableMetadataSync', 'chkEnablePeopleSync'].forEach(function (id) {
            var box = getEl(id);
            var section = box && box.closest('.stolon-collapsible-section');
            if (section) tileSwitches.push(zooidModule.bindTileToSwitch(section, box));
        });
    }

    function bindPage() {
        ZooidShared.initCollapsibles();

        // Each section ends in its own Save Bar.
        [
            ['thisServerContent', saveThisServer, 'ToastThisServerSaved', 'ErrorThisServerSave'],
            ['bandwidthConfigContent', saveBandwidthSettings, 'ToastBandwidthSaved', 'ErrorSaveBandwidth'],
            ['processingConfigContent', saveProcessingSettings, 'ToastProcessingSettingsSaved', 'ErrorSaveProcessingSettings'],
            ['contentSyncSettingsContent', saveContentSettings, 'ToastContentSettingsSaved', 'ErrorSaveContentSettings'],
            ['metadataSyncSettingsContent', saveMetadataSettings, 'ToastMetadataSettingsSaved', 'ErrorSaveMetadataSettings'],
            ['peopleSyncSettingsContent', savePeopleSettings, 'ToastPeopleSettingsSaved', 'ErrorSavePeopleSettings']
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
