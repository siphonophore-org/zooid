// zooid_connections.js
// The Connections tool: count cards, the buttons that make and use join codes, and one table of the connections, what
// waits here, the joins this server started, and the blocked servers. Each row opens in a sidecar.

import * as zooidModule from './configurationpage?name=zooid_shared.js';

// The names of the choices the mapping cards offer, in the order they list them.
export var SPLIT_RULES = ['Balanced', 'FillInOrder'];
export var VERSION_RULES = ['HighestQuality', 'Smallest', 'Newest', 'Ranked', 'KeepWhatIHave'];

var idKey = zooidModule.idKey;

// connectionsOf
// Lists the server entries this server accepted, in rank order.
//
// Inputs
// config [object]: The plugin configuration.
//
// Output
// [object[]]: The connections.
export function connectionsOf(config) {
    return ((config && config.Servers) || []).filter(function (s) { return !!(s && s.Identity && s.Identity.Accepted); });
}

// pendingRoute
// Builds the route that answers one waiting join or introduction.
//
// Inputs
// row [object]: The Pending row.
// verb [string]: Accept, Reject, or Ignore.
// ignored [boolean]: For Ignore, whether to hide or show it again.
//
// Output
// [string]: The route under Zooid.
export function pendingRoute(row, verb, ignored) {
    var route = 'Connections/Pending/' + encodeURIComponent(row.Kind) + '/' + encodeURIComponent(row.ServerId) + '/' + verb;
    if (verb === 'Accept' && row.Kind === 'IntroduceAsk') route += '?introducerId=' + encodeURIComponent(row.IntroducerId || '');
    if (verb === 'Ignore') route += '?ignored=' + (ignored ? 'true' : 'false');
    return route;
}

// mappingRows
// Turns stored library mappings into rows for the mapping editor, with each select's value as text.
//
// Inputs
// mappings [object[]]: The stored library mappings.
//
// Output
// [object[]]: The rows. StoredSourceLibraryId remembers the library a row started on.
export function mappingRows(mappings) {
    return (mappings || []).map(function (m) {
        var local = [m.LocalRootPath].concat(m.SplitRootPaths || []).map(function (p) { return String(p || '').trim(); }).filter(Boolean);
        var excluded = (m.ExcludedSourceFolders || []).map(function (p) { return String(p || '').trim(); }).filter(Boolean);
        return Object.assign({}, m, {
            IsEnabled: m.IsEnabled !== false,
            LocalFolders: local,
            ExcludedSourceFolders: excluded,
            SplitRule: m.SplitRule || 'Balanced',
            VersionRule: m.VersionRule || 'HighestQuality',
            VersionsPerTitle: String(m.VersionsPerTitle || 0),
            StoredSourceLibraryId: m.SourceLibraryId || ''
        });
    });
}

// findLibrary
// Finds a library by id, ignoring dashes and case.
function findLibrary(list, id) {
    return (list || []).filter(function (lib) { return idKey(lib.Id) === idKey(id); })[0] || null;
}

// mappingsToSave
// Turns the mapping editor's rows back into stored library mappings. Names and root folders come from the libraries
// picked, an empty path takes the library's first folder, and a row moved to another of their libraries drops its
// library filter, its left out folders, and its Always keep picks, which name items of the library it left.
//
// Inputs
// rows [object[]]: The editor's rows.
// theirs [object[]]: The libraries the connection offers, as { Id, Name, Locations }.
// locals [object[]]: This server's libraries, as { Id, Name, Locations }.
//
// Output
// [object[]]: The library mappings to store.
export function mappingsToSave(rows, theirs, locals) {
    return (rows || []).map(function (row) {
        var their = findLibrary(theirs, row.SourceLibraryId);
        var local = findLibrary(locals, row.LocalLibraryId);
        var moved = !!row.StoredSourceLibraryId && idKey(row.StoredSourceLibraryId) !== idKey(row.SourceLibraryId);
        var mapping = Object.assign({}, row);
        delete mapping.StoredSourceLibraryId;
        delete mapping.LocalFolders;
        var folders = (row.LocalFolders || []).map(function (p) { return String(p).trim(); }).filter(Boolean);
        // Without their library's folders, the row keeps the folders it was saved with.
        var theirFolders = (their && their.Locations && their.Locations.length) ? their.Locations.slice() : moved ? [] : (row.SourceFolders || []).slice();
        // Only folders their library still has stay left out. A row that leaves out every folder takes nothing.
        var excluded = moved ? [] : theirFolders.filter(function (f) { return (row.ExcludedSourceFolders || []).indexOf(f) >= 0; });
        var taken = theirFolders.filter(function (f) { return excluded.indexOf(f) < 0; });
        mapping.IsEnabled = row.IsEnabled !== false;
        mapping.SourceLibraryName = their ? their.Name : (row.SourceLibraryName || '');
        mapping.SourceFolders = theirFolders.length ? theirFolders : null;
        mapping.ExcludedSourceFolders = excluded.length ? excluded : null;
        // With their folders known, the main folder is the first one taken, and none when every folder is left out.
        mapping.SourceRootPath = theirFolders.length ? (taken[0] || '') : (moved ? '' : row.SourceRootPath) || '';
        mapping.LocalLibraryName = local ? local.Name : (row.LocalLibraryName || '');
        mapping.LocalRootPath = folders[0] || (local && (local.Locations || [])[0]) || '';
        mapping.SplitRootPaths = folders.length > 1 ? folders.slice(1) : null;
        mapping.SplitRule = row.SplitRule || 'Balanced';
        mapping.VersionRule = row.VersionRule || 'HighestQuality';
        mapping.VersionsPerTitle = Math.min(5, Math.max(0, parseInt(row.VersionsPerTitle, 10) || 0));
        if (moved) {
            mapping.FilteredItems = [];
            mapping.PermanentItems = null;
        }
        return mapping;
    });
}

// applyConnectionEdit
// Writes an editor's values into the matching entry of a fresh config, and moves it to its rank among the connections.
//
// Inputs
// config [object]: The fresh plugin configuration, changed in place.
// key [string]: The entry's key.
// values [object]: The fields to write.
// rank [number]: Its place among the connections, 1 first.
//
// Output
// [boolean]: Whether the entry was found.
export function applyConnectionEdit(config, key, values, rank) {
    var list = (config && config.Servers) || [];
    var server = list.filter(function (s) { return s && s.Key === key; })[0];
    if (!server) return false;
    Object.keys(values).forEach(function (field) { server[field] = values[field]; });
    var others = connectionsOf(config).filter(function (s) { return s !== server; });
    var before = others[Math.max(1, rank || 1) - 1];
    list.splice(list.indexOf(server), 1);
    list.splice(before ? list.indexOf(before) : list.length, 0, server);
    return true;
}

// zooid_connections
// lockEntryValid
// Checks an address lock entry the way the server reads it: an address, a range such as 203.0.113.0/24, or a host name.
//
// Inputs
// value [string]: The entry as typed.
//
// Output
// [boolean]: Whether the lock can use the entry.
export function lockEntryValid(value) {
    var text = String(value || '').trim();
    if (!text) return false;
    var slash = text.indexOf('/');
    var address = slash < 0 ? text : text.slice(0, slash);
    var prefix = slash < 0 ? null : text.slice(slash + 1);
    var v4 = /^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$/.exec(address);
    if (v4) {
        return v4.slice(1).every(function (n) { return Number(n) <= 255; }) && prefixValid(prefix, 32);
    }
    if (address.indexOf(':') >= 0) {
        return /^[0-9a-f:]+(:\d{1,3}(\.\d{1,3}){3})?$/i.test(address) && (address.match(/::/g) || []).length <= 1 && prefixValid(prefix, 128);
    }
    if (prefix !== null) return false;
    var host = text.toLowerCase().replace(/\.$/, '');
    var labels = host.split('.');
    return host.length <= 253
        && labels.every(function (l) { return /^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$/.test(l); })
        && !/^\d+$/.test(labels[labels.length - 1]);
}

// prefixValid
// Checks a range's prefix length, which may be left out.
//
// Inputs
// prefix [string|null]: The digits after the slash, or null when there is no slash.
// max [number]: The longest prefix the address family allows.
//
// Output
// [boolean]: Whether the prefix is missing or a whole number from 0 to max.
function prefixValid(prefix, max) {
    return prefix === null || (/^\d{1,3}$/.test(prefix) && Number(prefix) <= max);
}

// Builds the Connections page. It draws each section once, fills them from the config and the overview each time the
// page shows, and opens one connection at a time in an editor sidecar.
//
// Inputs
// view [HTMLElement]: The page the dashboard passes to the controller.
export default function (view) {
    'use strict';

    var make = zooidModule.make;
    var made = zooidModule.createZooidPage(view, { page: 'zooid_connections', bind: function () { bindPage(); }, load: function () { load(); startRefresh(); }, onHide: function () { stopRefresh(); closeEditor(); } });
    var shared = made.shared;

    var config = null;
    var overview = null;
    var localLibraries = [];
    var users = null;
    var loads = 0;
    var editor = null;
    var ui = {};

    // tr
    // Reads one of the plugin's strings in the viewer's language.
    function tr(key) { return shared.t.tr(key); }

    // format
    // Reads one of the plugin's strings and fills its {0}, {1} placeholders.
    function format() { return shared.t.format.apply(shared.t, arguments); }

    // apiRequest
    // Calls one of the plugin's routes.
    function apiRequest(path, method, data) {
        return shared.apiRequest(path, method, data);
    }

    // fetchJellyfin
    // Reads one of Jellyfin's own routes.
    function fetchJellyfin(path) {
        return ApiClient.fetch({ url: ApiClient.getUrl(path), type: 'GET', dataType: 'json' });
    }

    // fetchUsers
    // Reads this server's users once a load, for every user picker.
    function fetchUsers() {
        if (!users) users = fetchJellyfin('Users').catch(function () { return []; });
        return users;
    }

    // status
    // Builds a status line.
    function status() {
        return make('div', 'stolon-status-text', { role: 'status' });
    }

    // help
    // Builds a section's help line.
    function help(text) {
        return make('div', 'fieldDescription', null, text);
    }

    var labeled = zooidModule.labeled;

    // actionButton
    // Builds a button for an action in a section, with the status line it reports on beside it.
    //
    // Inputs
    // text [string]: The button's label.
    // onClick [function]: Called with the button and the status line.
    //
    // Output
    // [object]: element is the row, button the button, and line the status line.
    function actionButton(text, onClick) {
        var row = make('div', 'stolon-collapsible-actions stolon-flush');
        var button = make('button', 'raised stolon-button stolon-primary stolon-small', { is: 'emby-button', type: 'button' });
        button.appendChild(make('span', null, null, text));
        var line = status();
        button.addEventListener('click', function () { onClick(button, line); });
        row.appendChild(button);
        row.appendChild(line);
        return { element: row, button: button, line: line };
    }

    // tile
    // Puts a large checkbox in a row of its own, since a large checkbox grows to fill the row it sits in.
    //
    // Inputs
    // checkbox [object]: The large checkbox's handle.
    //
    // Output
    // [HTMLElement]: The row.
    function tile(checkbox) {
        var row = make('div', 'stolon-check-tiles');
        row.appendChild(checkbox.element);
        return row;
    }

    // rowButton
    // Builds an icon button for a table row.
    function rowButton(icon, label, onClick) {
        var button = make('button', 'stolon-row-btn', { is: 'emby-button', type: 'button', title: label, 'aria-label': label });
        button.appendChild(make('span', 'material-icons', { 'aria-hidden': 'true' }, icon));
        button.addEventListener('click', function () { onClick(button); });
        return button;
    }

    // mono
    // Builds text in the mono font, for IDs and fingerprints.
    function mono(text) {
        return make('span', 'stolon-mono', null, text || '');
    }

    // reportResult
    // Shows a route's { Status, Message } answer on a status line.
    //
    // Inputs
    // line [HTMLElement]: The status line.
    // result [object]: The answer, or null.
    // fallback [string]: The message when the answer has none.
    //
    // Output
    // [boolean]: Whether it succeeded.
    function reportResult(line, result, fallback) {
        var code = result ? result.Status : 0;
        var message = (result && result.Message) || fallback;
        if (code === 202) shared.setStatus(line, message, false, { timeout: 0, state: 'info' });
        else shared.setStatus(line, message, code !== 200, code === 200 ? undefined : { timeout: 0 });
        return code === 200;
    }

    // STATES
    // The color and label of each row state in the table.
    var STATES = {
        Connected: { color: 'green', key: 'StatusConnected' },
        Off: { color: 'gray', key: 'Disabled' },
        Waiting: { color: 'orange', key: 'HeaderWaiting' },
        Ignored: { color: 'gray', key: 'StatusIgnored' },
        Joining: { color: 'blue', key: 'StatusJoining' },
        Blocked: { color: 'red', key: 'StatusBlocked' }
    };

    // DIRECTION_COLORS
    // The badge color of each direction, as the release's server list drew them.
    var DIRECTION_COLORS = { Pull: 'green', Push: 'blue', Sync: 'purple' };
    var DIRECTION_KEYS = { Pull: 'ModePull', Push: 'ModePush', Sync: 'TabSync' };

    // KINDS
    // The label of each kind of row that waits here.
    var KINDS = { Join: 'ButtonJoin', IntroduceAsk: 'KindIntroductionAsk', Introduction: 'KindIntroduction' };

    // isHolder
    // Says whether this server keeps a pool cache, which takes a pool share and a link cache.
    //
    // Inputs
    // cfg [object]: The plugin configuration.
    //
    // Output
    // [boolean]: Whether this server is a holder.
    function isHolder(cfg) {
        if (!cfg || !(cfg.PoolSharePercent > 0)) return false;
        return !!cfg.LinkCacheSizing && cfg.LinkCacheSizing !== 'Off';
    }

    // renderCards
    // Fills the count cards from the overview: connections, what waits, joins this server started, open join codes, and blocked servers.
    function renderCards() {
        var o = overview || {};
        var waiting = (o.Pending || []).filter(function (p) { return !p.Ignored; }).length;
        shared.renderCards(view.querySelector('#connectionsCards'), [
            { label: tr('TabConnections'), count: (o.Connections || []).length, color: 'green' },
            { label: tr('HeaderWaiting'), count: waiting, color: waiting ? 'orange' : 'gray' },
            { label: tr('StatusJoining'), count: (o.Outgoing || []).length, color: 'blue' },
            { label: tr('HeaderOpenCodes'), count: (o.Codes || []).length, color: 'purple' },
            { label: tr('StatusBlocked'), count: (o.Blocked || []).length, color: (o.Blocked || []).length ? 'red' : 'gray' }
        ]);
    }

    // ensureTable
    // Builds the table of every row, once.
    function ensureTable() {
        if (ui.table) return ui.table;
        ui.table = zooidModule.createPaginatedTable(view, shared, {
            containerId: 'connectionsTable',
            endpoint: 'Connections/Rows',
            pagination: { pageSize: 50 },
            search: { enabled: true, placeholder: tr('PlaceholderSearchConnections') },
            filters: {
                label: tr('LabelState'),
                options: ['Connected', 'Off', 'Waiting', 'Joining', 'Blocked'].map(function (state) { return { value: state, label: tr(STATES[state].key) }; })
            },
            emptyState: { message: tr('EmptyConnections'), filteredMessage: tr('EmptyConnectionsMatch') },
            columns: [
                {
                    key: 'Name',
                    type: 'custom',
                    render: function (row) {
                        var sub = [row.Fingerprint, row.Url].filter(Boolean);
                        if (row.State === 'Waiting' || row.State === 'Ignored') {
                            sub = [tr(KINDS[row.PendingKind] || 'ButtonJoin')].concat(row.IntroducerName ? [format('LabelIntroducedByName', row.IntroducerName)] : []).concat(sub);
                        }
                        if (row.State === 'Joining' && row.LastAnswer) sub.push(row.LastAnswer);
                        var name = shared.escapeHtml(row.Name || row.Fingerprint);
                        return '<div class="stolon-table-item-info">' +
                            (row.Rank
                                ? '<div class="stolon-table-item-title zooid-ranked"><span class="zooid-rank">' + row.Rank + '</span><span class="zooid-ranked-name">' + name + '</span></div>'
                                : '<div class="stolon-table-item-title">' + name + '</div>') +
                            '<div class="stolon-table-item-sub">' + shared.escapeHtml(sub.join(' · ')) + '</div></div>';
                    }
                },
                {
                    key: 'Badges',
                    type: 'custom',
                    render: function (row) {
                        var badges = [];
                        if (row.Direction) badges.push(shared.badge(DIRECTION_COLORS[row.Direction] || 'gray', tr(DIRECTION_KEYS[row.Direction] || 'ModePull')));
                        if (row.Role === 'Depot' && row.Rank) badges.push(shared.badge('teal', tr('RoleDepot')));
                        if (row.IsManager) badges.push(shared.badge('yellow', tr('LabelManager')));
                        if (row.ManagedHere) badges.push(shared.badge('pink', tr('LabelManagedHere')));
                        return badges.join(' ');
                    }
                },
                { key: 'State', type: 'status' }
            ],
            getDisplayStatus: function (row) { return tr((STATES[row.State] || STATES.Off).key); },
            getStatusClass: function (row) { return (STATES[row.State] || STATES.Off).color; },
            actions: { onRowClick: openRow }
        });
        return ui.table;
    }

    // openRow
    // Opens a row in the sidecar its state calls for.
    function openRow(row) {
        if (row.State === 'Connected' || row.State === 'Off') openEditor(row.ServerId);
        else if (row.State === 'Waiting' || row.State === 'Ignored') openWaiting(row);
        else if (row.State === 'Joining') openJoining(row);
        else if (row.State === 'Blocked') unblock(row);
    }

    // sidecar
    // Opens a sidecar for an action, with no fields to keep unsaved.
    //
    // Inputs
    // options [object]: title, subtitle, body, saveText, onSave, and actions, as openEditorSidecar takes them.
    //
    // Output
    // [object]: The sidecar.
    function sidecar(options) {
        closeEditor();
        var handle = zooidModule.openEditorSidecar(Object.assign({
            page: made.page,
            isNew: true,
            serialize: function () { return ''; },
            onClose: function () { if (editor === handle) editor = null; }
        }, options));
        editor = handle;
        return handle;
    }

    // details
    // Builds a definition list of a row's details.
    function details(pairs) {
        return zooidModule.createDefinitionList({ items: pairs.filter(function (p) { return p[1]; }).map(function (p) { return { label: p[0], value: p[1] }; }) }).element;
    }

    // openMakeCode
    // Opens the sidecar that makes a join code, shows the code to copy, and lists the open codes to withdraw.
    function openMakeCode() {
        var body = make('div', 'stolon-stack');
        var line = status();
        body.appendChild(help(tr('HelpJoinCodes')));
        var url = zooidModule.createInputField({ label: tr('LabelServerUrl'), help: tr('HelpCodeServerUrl'), placeholder: (config.OwnUrls || [])[0] || 'https://jellyfin.example.com' });
        var acceptOnUse = zooidModule.createCheckboxField({ label: tr('LabelAcceptOnUse'), help: tr('HelpAcceptOnUse'), checked: true });
        var made = zooidModule.createCopyField({ label: tr('LabelJoinCode'), wrap: true });
        var madeField = labeled(tr('LabelJoinCode'), made.element, tr('HelpMadeCode'));
        madeField.classList.add('stolon-hidden');
        var codes = zooidModule.createDataTable({
            label: tr('HeaderOpenCodes'),
            rowKey: 'CodeId',
            rows: (overview && overview.Codes) || [],
            emptyText: tr('EmptyJoinCodes'),
            columns: [
                { key: 'CodeId', label: tr('LabelCode'), render: function (row) { return mono(row.CodeId); } },
                { key: 'ExpiresUnix', label: tr('LabelExpires'), render: function (row) { return shared.formatDate(new Date(row.ExpiresUnix * 1000)); } },
                { key: 'AcceptOnUse', label: tr('LabelAcceptOnUse'), render: function (row) { return row.AcceptOnUse ? tr('Yes') : tr('No'); } },
                { key: 'Used', label: tr('LabelUsed'), render: function (row) { return row.Used ? tr('Yes') : tr('No'); } },
                { key: 'actions', label: '', sortable: false, align: 'end', render: function (row) { return rowButton('delete', tr('ButtonWithdraw'), function () { withdrawCode(row, codes); }); } }
            ]
        });
        [line, url.element, acceptOnUse.element, madeField, make('h3', 'stolon-subsection-title', null, tr('HeaderOpenCodes')), codes.element].forEach(function (n) { body.appendChild(n); });
        sidecar({
            title: tr('ButtonMakeJoinCode'),
            body: body,
            saveText: tr('ButtonMakeJoinCode'),
            onSave: function () {
                return apiRequest('Connections/Codes', 'POST', { Url: url.getValue().trim() || null, AcceptOnUse: acceptOnUse.getValue() }).then(function (result) {
                    if (!result || result.Status !== 200) {
                        shared.setStatus(line, (result && result.Message) || tr('ErrorMakeJoinCode'), true, { timeout: 0 });
                        return false;
                    }
                    made.setValue(result.Message);
                    madeField.classList.remove('stolon-hidden');
                    shared.setStatus(line, tr('ToastJoinCodeMade'), false);
                    return reload().then(function () { codes.setRows(overview.Codes || []); return false; });
                }, function () {
                    shared.setStatus(line, tr('ErrorMakeJoinCode'), true, { timeout: 0 });
                    return false;
                });
            }
        });
    }

    // withdrawCode
    // Withdraws an open join code, so it can no longer be used.
    function withdrawCode(row, codes) {
        apiRequest('Connections/Codes/' + encodeURIComponent(row.CodeId), 'DELETE').then(function () {
            shared.setStatus('connectionsStatus', tr('ToastJoinCodeWithdrawn'), false);
            return reload().then(function () { codes.setRows(overview.Codes || []); });
        }, function () {
            shared.setStatus('connectionsStatus', tr('ErrorWithdrawJoinCode'), true, { timeout: 10000 });
        });
    }

    // openUseCode
    // Opens the sidecar that joins the server whose code was pasted.
    function openUseCode() {
        var body = make('div', 'stolon-stack');
        var line = status();
        var code = zooidModule.createInputField({ label: tr('LabelJoinCode') });
        var privateNetwork = zooidModule.createCheckboxField({ label: tr('LabelAllowPrivateNetwork'), help: tr('HelpCodePrivateNetwork') });
        [line, help(tr('HelpUseCode')), code.element, privateNetwork.element].forEach(function (n) { body.appendChild(n); });
        sidecar({
            title: tr('HeaderUseCode'),
            body: body,
            saveText: tr('ButtonJoin'),
            onSave: function () {
                var text = code.getValue().trim();
                if (!text) {
                    shared.setStatus(line, tr('ErrorEnterJoinCode'), true);
                    return false;
                }
                return apiRequest('Connections/Join', 'POST', { Code: text, AllowPrivateNetwork: privateNetwork.getValue() }).then(function (result) {
                    var ok = reportResult(line, result, tr('ErrorJoin'));
                    if (ok) shared.setStatus('connectionsStatus', result.Message, false);
                    return load().then(function () { return ok; });
                }, function () {
                    shared.setStatus(line, tr('ErrorJoin'), true, { timeout: 0 });
                    return false;
                });
            }
        });
    }

    // openWaiting
    // Opens a join or introduction that waits here, to accept, reject, or hide it.
    function openWaiting(row) {
        var body = make('div', 'stolon-stack');
        var line = status();
        body.appendChild(line);
        body.appendChild(help(tr('HelpWaitingItem')));
        body.appendChild(details([
            [tr('LabelType'), tr(KINDS[row.PendingKind] || 'ButtonJoin')],
            [tr('LabelFingerprint'), row.Fingerprint],
            [tr('LabelServerUrl'), row.Url],
            [tr('LabelIntroducedBy'), row.IntroducerName],
            [tr('LabelArrived'), row.AtUnix ? shared.formatRelativeTime(new Date(row.AtUnix * 1000)) : '']
        ]));
        var ignored = row.State === 'Ignored';
        var handle = sidecar({
            title: row.Name || row.Fingerprint,
            subtitle: row.Fingerprint,
            body: body,
            saveText: tr('ButtonAccept'),
            actions: [
                { text: tr('ButtonReject'), icon: 'close', variant: 'destructive', onClick: function () { answer(row, 'Reject', false, line, handle); } },
                { text: tr(ignored ? 'ButtonShowAgain' : 'ButtonIgnore'), icon: ignored ? 'visibility' : 'visibility_off', onClick: function () { answer(row, 'Ignore', !ignored, line, handle); } }
            ],
            onSave: function () { return answer(row, 'Accept', false, line, null); }
        });
    }

    // answer
    // Accepts, rejects, or ignores one waiting join or introduction.
    //
    // Inputs
    // row [object]: The table row.
    // verb [string]: Accept, Reject, or Ignore.
    // ignored [boolean]: For Ignore, whether to hide or show it again.
    // line [HTMLElement]: The sidecar's status line.
    // handle [object]: The sidecar to close once done, or null when Save closes it.
    //
    // Output
    // [Promise]: Resolves with whether it was done.
    function answer(row, verb, ignored, line, handle) {
        var done = { Accept: 'ToastAccepted', Reject: 'ToastRejected', Ignore: ignored ? 'ToastIgnored' : 'ToastShownAgain' }[verb];
        return apiRequest(pendingRoute({ Kind: row.PendingKind, ServerId: row.ServerId, IntroducerId: row.IntroducerId }, verb, ignored), 'POST').then(function (result) {
            if (verb === 'Accept' && !reportResult(line, result, tr('ErrorAnswer'))) return false;
            shared.setStatus('connectionsStatus', verb === 'Accept' ? (result && result.Message) || tr(done) : tr(done), false);
            if (handle) handle.close();
            return load().then(function () { return true; });
        }, function () {
            shared.setStatus(line, tr('ErrorAnswer'), true, { timeout: 0 });
            return false;
        });
    }

    // openJoining
    // Opens a join this server started, to try it again or withdraw it.
    function openJoining(row) {
        var body = make('div', 'stolon-stack');
        var line = status();
        body.appendChild(line);
        body.appendChild(help(tr('HelpStartedJoins')));
        body.appendChild(details([
            [tr('LabelServerUrl'), row.Url],
            [tr('LabelFingerprint'), row.Fingerprint],
            [tr('LabelLastAnswer'), row.LastAnswer],
            [tr('LabelExpires'), row.ExpiresUnix ? shared.formatDate(new Date(row.ExpiresUnix * 1000)) : '']
        ]));
        var handle = sidecar({
            title: row.Url,
            subtitle: row.Fingerprint,
            body: body,
            saveText: tr('ButtonTryAgain'),
            actions: [{ text: tr('ButtonWithdraw'), icon: 'delete', variant: 'destructive', onClick: function () {
                apiRequest('Connections/Outgoing/' + encodeURIComponent(row.ServerId), 'DELETE').then(function () {
                    handle.close();
                    shared.setStatus('connectionsStatus', tr('ToastJoinWithdrawn'), false);
                    return load();
                }, function () {
                    shared.setStatus(line, tr('ErrorWithdrawJoin'), true, { timeout: 0 });
                });
            } }],
            onSave: function () {
                return apiRequest('Connections/Outgoing/' + encodeURIComponent(row.ServerId) + '/Retry', 'POST').then(function (result) {
                    var ok = reportResult(line, result, tr('ErrorJoin'));
                    return load().then(function () { return ok; });
                }, function () {
                    shared.setStatus(line, tr('ErrorJoin'), true, { timeout: 0 });
                    return false;
                });
            }
        });
    }

    // unblock
    // Asks first, then unblocks a server ID.
    function unblock(row) {
        zooidModule.confirmDialog(tr('ConfirmUnblockDetail'), { title: format('TitleUnblock', row.Fingerprint || row.ServerId), confirmText: tr('ButtonUnblock') }).then(function (confirmed) {
            if (confirmed) return setBlocked(row.ServerId, false);
        });
    }

    // setBlocked
    // Blocks or unblocks a server ID. Blocking also cuts its connection, and the server forgets its rows.
    //
    // Inputs
    // serverId [string]: The server ID.
    // blocked [boolean]: Whether to block it.
    //
    // Output
    // [Promise]: Resolves once the page is read again.
    function setBlocked(serverId, blocked) {
        return apiRequest('Connections/' + encodeURIComponent(serverId) + '/Block?blocked=' + (blocked ? 'true' : 'false'), 'POST').then(function () {
            shared.setStatus('connectionsStatus', tr(blocked ? 'ToastBlocked' : 'ToastUnblocked'), false);
            return load();
        }, function () {
            shared.setStatus('connectionsStatus', tr(blocked ? 'ErrorBlock' : 'ErrorUnblock'), true, { timeout: 10000 });
        });
    }

    // The poller that reads the overview again while the page shows.
    var refreshPoller = null;

    // startRefresh
    // Reads the cards and the table again every 15 seconds while the page and the browser tab show, so a join or an
    // introduction that arrives shows without a reload. A sidecar that is open is left alone.
    function startRefresh() {
        stopRefresh();
        refreshPoller = made.page.createPoller(function () { if (!editor) return reload(); }, 15000);
        refreshPoller.start(false);
    }

    // stopRefresh
    // Stops reading the page again.
    function stopRefresh() {
        if (refreshPoller) refreshPoller.stop();
        refreshPoller = null;
    }

    // reload
    // Reads the overview again and redraws the cards and the table, leaving the config as it is.
    //
    // Output
    // [Promise]: Resolves once drawn.
    function reload() {
        return apiRequest('Connections', 'GET').then(function (answer) {
            overview = answer || {};
            renderCards();
            return fillTable();
        });
    }

    // fillTable
    // Loads the table the first time and refreshes it after, keeping what is open.
    //
    // Output
    // [Promise]: Resolves once the rows are drawn.
    function fillTable() {
        var table = ensureTable();
        var first = !ui.tableLoaded;
        ui.tableLoaded = true;
        return (first ? table.load() : table.refresh()).catch(function () {
            shared.setStatus('connectionsStatus', tr('ErrorConnectionsLoad'), true, { timeout: 0 });
            return null;
        });
    }

    // load
    // Reads the config, the overview, and this server's libraries, then fills the page. A later load drops the answers of
    // an earlier one.
    //
    // Output
    // [Promise]: Resolves once the page is filled.
    function load() {
        var current = ++loads;
        users = null;
        return Promise.all([
            shared.getConfig(),
            apiRequest('Connections', 'GET'),
            fetchJellyfin('Library/VirtualFolders').catch(function () { return []; })
        ]).then(function (answers) {
            if (current !== loads) return;
            config = answers[0] || {};
            overview = answers[1] || {};
            localLibraries = (answers[2] || []).map(function (f) { return { Id: f.ItemId, Name: f.Name, Locations: f.Locations || [] }; });
            renderCards();
            view.querySelector('#connectionsNoUrl').classList.toggle('stolon-hidden', (config.OwnUrls || []).length > 0);
            return fillTable();
        }, function () {
            if (current === loads) shared.setStatus('connectionsStatus', tr('ErrorConnectionsLoad'), true, { timeout: 0 });
        });
    }

    // closeEditor
    // Closes the open editor, if any.
    function closeEditor() {
        if (editor) editor.close();
        editor = null;
    }

    // editorSection
    // Adds a collapsible section to an editor's body.
    function editorSection(body, title, icon, open) {
        var content = make('div', 'stolon-stack');
        var handle = zooidModule.createCollapsibleSection({ title: title, icon: icon, content: content, collapsed: !open });
        body.appendChild(handle.element);
        return { handle: handle, content: content, element: handle.element };
    }

    // choices
    // Builds a repeater select's choices from enum names and their string keys.
    function choices(names, keys) {
        return names.map(function (name, i) { return { value: name, label: tr(keys[i]) }; });
    }

    // openEditor
    // Opens one connection in an editor sidecar.
    //
    // Inputs
    // serverId [string]: The connection's server ID.
    function openEditor(serverId) {
        var conns = connectionsOf(config);
        var server = conns.filter(function (s) { return s.Identity.ServerId === serverId; })[0];
        if (!server) return;
        closeEditor();
        var row = (overview.Connections || []).filter(function (r) { return r.ServerId === serverId; })[0];
        var built = buildEditor(server, conns, localContext(row && row.ManagedHere));
        var key = server.Key;
        var handle = zooidModule.openEditorSidecar({
            title: shared.serverDisplayName(server),
            subtitle: (overview.Connections || []).filter(function (r) { return r.ServerId === serverId; }).map(function (r) { return r.Fingerprint; })[0] || '',
            body: built.body,
            page: made.page,
            ready: built.ready,
            saveText: tr('Save'),
            deleteText: tr('Disconnect'),
            serialize: function () { return JSON.stringify([built.read(), built.rank()]); },
            actions: [{ text: tr('ButtonBlock'), icon: 'block', variant: 'destructive', onClick: function (sidecar) { block(server, sidecar); } }],
            onSave: function () {
                if (!built.valid()) return false;
                var values = built.read();
                var rank = built.rank();
                var found = true;
                return shared.saveConfigWith(function (fresh) {
                    found = applyConnectionEdit(fresh, key, values, rank);
                }).then(function (saved) {
                    if (!found) throw new Error(tr('ErrorConnectionGone'));
                    config = saved;
                    shared.setStatus('connectionsStatus', tr('ToastConnectionSaved'), false);
                    reload();
                    return true;
                }).catch(function (err) {
                    shared.setStatus(built.line, (err && err.message) || tr('ErrorConnectionSave'), true, { timeout: 0 });
                    return false;
                });
            },
            onDelete: function (close) { disconnect(server, close); },
            onClose: function () { if (editor === handle) editor = null; }
        });
        editor = handle;
    }

    // cut
    // Asks first, then disconnects a connection. The server forgets its rows.
    function disconnect(server, close) {
        var name = shared.serverDisplayName(server);
        zooidModule.confirmDialog(tr('ConfirmDisconnectDetail'), { title: format('TitleDisconnect', name), confirmText: tr('Disconnect'), destructive: true }).then(function (confirmed) {
            if (!confirmed) return;
            return apiRequest('Connections/' + encodeURIComponent(server.Identity.ServerId) + '/Disconnect', 'POST').then(function () {
                close();
                shared.setStatus('connectionsStatus', format('ToastDisconnected', name), false);
                return load();
            }, function () {
                shared.setStatus('connectionsStatus', tr('ErrorDisconnect'), true, { timeout: 10000 });
            });
        });
    }

    // block
    // Asks first, then blocks a connection's server, which disconnects it.
    function block(server, handle) {
        var name = shared.serverDisplayName(server);
        zooidModule.confirmDialog(tr('ConfirmBlockDetail'), { title: format('TitleBlock', name), confirmText: tr('ButtonBlock'), destructive: true }).then(function (confirmed) {
            if (!confirmed) return;
            handle.close();
            return setBlocked(server.Identity.ServerId, true);
        });
    }

    // localContext
    // Builds what the editor reads for a connection of this server.
    //
    // Inputs
    // manages [boolean]: Whether that connection names this server as its manager.
    //
    // Output
    // [object]: The editor's context.
    function localContext(manages) {
        return {
            managed: false,
            manages: !!manages,
            holder: isHolder(config),
            defaultOffered: config.DefaultOfferedLibraryIds || [],
            libraries: localLibraries,
            fetchUsers: fetchUsers,
            history: config.EnableHistorySync === true,
            theirUsers: function (server) { return apiRequest('Sync/History/Users/' + encodeURIComponent(server.Identity.ServerId), 'GET'); },
            theirLibraries: function (server) { return apiRequest('Config/SourceLibraries', 'POST', shared.requestFor(server)); }
        };
    }

    // managedContext
    // Builds what the editor reads for a connection of a server this one manages, from what that server showed.
    //
    // Inputs
    // managedId [string]: The managed server's ID.
    // managed [object]: What it showed.
    //
    // Output
    // [object]: The editor's context.
    function managedContext(managedId, managed) {
        var cache = managed.Cache || {};
        return {
            managed: true,
            manages: false,
            managerId: managed.ManagerServerId || '',
            holder: (cache.PoolSharePercent || 0) > 0 && (cache.LinkCacheSizing || 'Off') !== 'Off',
            defaultOffered: managed.DefaultOfferedLibraryIds || [],
            libraries: managed.Libraries || [],
            fetchUsers: function () { return Promise.resolve(managed.Users || []); },
            theirLibraries: function (server) {
                return apiRequest('Connections/' + encodeURIComponent(managedId) + '/Managed/Connections/' + encodeURIComponent(server.Identity.ServerId) + '/Libraries', 'GET');
            }
        };
    }

    // openManaged
    // Opens a server this one manages in a sidecar: its pool cache, its cache settings, and its connections.
    //
    // Inputs
    // managedId [string]: The managed server's ID.
    function openManaged(managedId) {
        closeEditor();
        var body = make('div', 'stolon-stack');
        var line = status();
        body.appendChild(line);
        var form = null;
        var managed = null;
        var name = (overview.Connections || []).filter(function (r) { return r.ServerId === managedId; }).map(function (r) { return r.Name; })[0] || '';
        var ready = apiRequest('Connections/' + encodeURIComponent(managedId) + '/Managed', 'GET').then(function (answer) {
            managed = answer || {};
            form = buildManaged(body, managedId, managed);
        }, function (err) {
            shared.setStatus(line, (err && err.message) || format('ErrorManagedLoad', name), true, { timeout: 0 });
        });
        var handle = zooidModule.openEditorSidecar({
            title: format('TitleManageServer', name),
            subtitle: (overview.Connections || []).filter(function (r) { return r.ServerId === managedId; }).map(function (r) { return r.Fingerprint; })[0] || '',
            body: body,
            page: made.page,
            ready: ready,
            saveText: tr('Save'),
            isNew: true,
            serialize: function () { return form ? JSON.stringify(form.read()) : ''; },
            onSave: function () {
                if (!form) return false;
                return apiRequest('Connections/' + encodeURIComponent(managedId) + '/Managed/Cache', 'POST', form.read()).then(function () {
                    shared.setStatus('connectionsStatus', format('ToastManagedSaved', name), false);
                    return true;
                }, function (err) {
                    shared.setStatus(line, (err && err.message) || tr('ErrorConnectionSave'), true, { timeout: 0 });
                    return false;
                });
            },
            onClose: function () { if (editor === handle) editor = null; }
        });
        editor = handle;
    }

    // buildManaged
    // Draws a managed server's pool cache, cache settings, and connections into its sidecar.
    //
    // Inputs
    // body [HTMLElement]: The sidecar's body.
    // managedId [string]: The managed server's ID.
    // managed [object]: What it showed.
    //
    // Output
    // [object]: read(), the cache settings to save.
    function buildManaged(body, managedId, managed) {
        var cache = managed.Cache || {};
        var pool = managed.Pool || {};

        // Connections, each opened in the connection editor against the managed server.
        var connections = editorSection(body, tr('TabConnections'), 'hub', true);
        connections.content.appendChild(help(format('HelpManagedConnections', managed.Name || '')));
        var list = make('div', 'stolon-stack');
        (managed.Servers || []).forEach(function (server, i) {
            var item = make('button', 'zooid-managed-row', { is: 'emby-button', type: 'button' });
            var title = make('div', 'stolon-table-item-title zooid-ranked');
            title.appendChild(make('span', 'zooid-rank', null, String(i + 1)));
            title.appendChild(make('span', 'zooid-ranked-name', null, shared.serverDisplayName(server)));
            item.appendChild(title);
            var badges = make('span', 'zooid-managed-badges');
            badges.innerHTML = shared.badge(DIRECTION_COLORS[server.Mode] || 'gray', tr(DIRECTION_KEYS[server.Mode] || 'ModePull')) +
                (server.Identity && server.Identity.ServerId === managed.ManagerServerId ? ' ' + shared.badge('yellow', tr('LabelManager')) : '') +
                (server.IsEnabled === false ? ' ' + shared.badge('gray', tr('Off')) : '');
            item.appendChild(badges);
            item.addEventListener('click', function () { openManagedConnection(managedId, managed, server.Identity.ServerId); });
            list.appendChild(item);
        });
        connections.content.appendChild(list);

        // Cache settings, with the pool cache's state above them.
        var section = editorSection(body, tr('HeaderPoolCache'), 'storage', true);
        if (pool.Enabled) {
            section.content.appendChild(zooidModule.createUsageMeter({ label: tr('HeaderPoolCache'), bytes: true, used: pool.UsedBytes || 0, total: pool.LimitBytes || 0 }).element);
            if (!pool.Online && pool.SetUp) section.content.appendChild(help(tr('HelpPoolOffline')));
            section.content.appendChild(help(pool.MonthLimitBytes ? format('StatusPoolMonthLimit', shared.formatSize(pool.MonthUsedBytes || 0), shared.formatSize(pool.MonthLimitBytes)) : format('StatusPoolMonth', shared.formatSize(pool.MonthUsedBytes || 0))));
        }

        function select(label, helpText, options, value) {
            return zooidModule.createSelectField({ label: label, help: helpText, options: options.map(function (o) { return { value: o[0], text: tr(o[1]) }; }), value: value });
        }
        function number(label, helpText, value, min, max) {
            return zooidModule.createInputField({ label: label, help: helpText, type: 'number', min: min, max: max, value: String(value == null ? 0 : value) });
        }
        var sizing = select(tr('LabelCacheSize'), tr('HelpSetsMostDiskCache'), [['Off', 'Off'], ['All', 'OptionUseAllAvailable'], ['Fixed', 'OptionUseUpFixed'], ['Percent', 'OptionUsePercentageAvailable']], cache.LinkCacheSizing || 'Off');
        var sizeGb = number(tr('LabelFixedAmountGB'), tr('Help0UsesAllAvailable'), cache.LinkCacheSizeGb, 0);
        var percent = number(tr('LabelShareAvailableSpace'), tr('HelpSetsShareAvailableSpace'), cache.LinkCachePercent || 50, 1, 100);
        var path = zooidModule.createInputField({ label: tr('LabelCacheLocation'), help: tr('HelpKeepsFilesZooidLinks'), value: cache.LinkCachePath || '', placeholder: tr('Default') });
        var retention = number(tr('LabelCacheRetentionDays'), tr('HelpKeepsFileManyDays'), cache.LinkCacheRetentionDays, 0, 3650);
        var ahead = number(tr('LabelPreCacheEpisodes'), tr('HelpCachesManyEpisodesAhead'), cache.LinkCachePreCacheEpisodes, 0, 50);
        var order = select(tr('LabelRemovalOrder'), tr('HelpDecidesWhichFileDropped'), [['LastPlayed', 'OptionLastPlayedLongest'], ['Oldest', 'OptionOldestCacheFirst'], ['Newest', 'OptionNewestCacheFirst'], ['Largest', 'OptionLargestFirst']], cache.LinkCacheRemovalOrder || 'LastPlayed');
        var share = number(tr('LabelPoolShare'), tr('HelpPoolShare'), cache.PoolSharePercent, 0, 100);
        var holders = number(tr('LabelHoldersPerTitle'), tr('HelpHoldersPerTitle'), cache.HoldersPerTitle || 2, 1, 5);
        var files = number(tr('LabelPoolFilesPerRun'), tr('HelpPoolFilesPerRun'), cache.PoolFilesPerRun, 0, 100000);
        var size = number(tr('LabelPoolGbPerRun'), tr('HelpPoolGbPerRun'), cache.PoolGbPerRun, 0, 1000000);
        var speed = number(tr('LabelPoolFillSpeed'), tr('HelpPoolFillSpeed'), cache.PoolFillSpeedMbps, 0, 100000);
        var data = number(tr('LabelMonthlyData'), tr('HelpMonthlyData'), cache.MonthlyDataGb, 0, 1000000);
        var cacheOnly = make('div', 'stolon-stack');
        var poolOnly = make('div', 'stolon-stack');
        section.content.appendChild(sizing.element);
        [sizeGb, percent, path, retention, ahead, order].forEach(function (f) { cacheOnly.appendChild(f.element); });
        section.content.appendChild(cacheOnly);
        cacheOnly.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderPoolCache')));
        cacheOnly.appendChild(help(tr('HelpPoolCache')));
        cacheOnly.appendChild(share.element);
        [holders, files, size, speed, data].forEach(function (f) { poolOnly.appendChild(f.element); });
        cacheOnly.appendChild(poolOnly);

        // reflect
        // Shows what each Cache size choice uses, and the pool's settings while it has a share.
        function reflect() {
            var mode = sizing.getValue() || 'Off';
            cacheOnly.classList.toggle('stolon-hidden', mode === 'Off');
            sizeGb.element.classList.toggle('stolon-hidden', mode !== 'Fixed');
            percent.element.classList.toggle('stolon-hidden', mode !== 'Percent');
            poolOnly.classList.toggle('stolon-hidden', (parseInt(share.getValue(), 10) || 0) <= 0);
        }
        sizing.element.addEventListener('change', reflect);
        share.element.addEventListener('input', reflect);
        reflect();

        function whole(field, low, high, fallback) {
            var value = parseInt(field.getValue(), 10);
            return isNaN(value) ? fallback : Math.min(high, Math.max(low, value));
        }

        return {
            read: function () {
                return {
                    LinkCacheSizing: sizing.getValue() || 'Off',
                    LinkCacheSizeGb: whole(sizeGb, 0, 100000, 0),
                    LinkCachePercent: whole(percent, 1, 100, 50),
                    LinkCachePath: String(path.getValue() || '').trim(),
                    LinkCacheRetentionDays: whole(retention, 0, 3650, 30),
                    LinkCachePreCacheEpisodes: whole(ahead, 0, 50, 2),
                    LinkCacheRemovalOrder: order.getValue() || 'LastPlayed',
                    PoolSharePercent: whole(share, 0, 100, 0),
                    HoldersPerTitle: whole(holders, 1, 5, 2),
                    PoolFilesPerRun: whole(files, 0, 100000, 25),
                    PoolGbPerRun: whole(size, 0, 1000000, 100),
                    PoolFillSpeedMbps: whole(speed, 0, 100000, 0),
                    MonthlyDataGb: whole(data, 0, 1000000, 0)
                };
            }
        };
    }

    // openManagedConnection
    // Opens one connection of a managed server in the connection editor, and saves it there.
    //
    // Inputs
    // managedId [string]: The managed server's ID.
    // managed [object]: What that server showed.
    // serverId [string]: The connection's server ID there.
    function openManagedConnection(managedId, managed, serverId) {
        var conns = managed.Servers || [];
        var server = conns.filter(function (s) { return s.Identity && s.Identity.ServerId === serverId; })[0];
        if (!server) return;
        closeEditor();
        var built = buildEditor(server, conns, managedContext(managedId, managed));
        var handle = zooidModule.openEditorSidecar({
            title: shared.serverDisplayName(server),
            subtitle: format('SubtitleManagedOn', managed.Name || ''),
            body: built.body,
            page: made.page,
            ready: built.ready,
            saveText: tr('Save'),
            isNew: true,
            serialize: function () { return JSON.stringify([built.read(), built.rank()]); },
            onSave: function () {
                if (!built.valid()) return false;
                var edit = Object.assign({}, built.read(), { Rank: built.rank() });
                return apiRequest('Connections/' + encodeURIComponent(managedId) + '/Managed/Connections/' + encodeURIComponent(serverId), 'POST', edit).then(function () {
                    shared.setStatus('connectionsStatus', format('ToastManagedSaved', managed.Name || ''), false);
                    // Back to the managed server, so its next connection is one click away.
                    setTimeout(function () { openManaged(managedId); }, 0);
                    return true;
                }, function (err) {
                    shared.setStatus(built.line, (err && err.message) || tr('ErrorConnectionSave'), true, { timeout: 0 });
                    return false;
                });
            },
            onClose: function () { if (editor === handle) editor = null; }
        });
        editor = handle;
    }

    // historySection
    // Builds the History section: the users here that connection may sync, and who each user it offers is here.
    // It is grayed out, with the reason above it, while history sync is off or the Direction is not Sync.
    //
    // Inputs
    // body [HTMLElement]: The editor's body.
    // server [object]: The connection's entry.
    // ctx [object]: The editor's context.
    //
    // Output
    // [object]: ready, which resolves once the lists are drawn, read(), which gives the fields to save, valid(), and
    // reflect(mode), which grays the section out or not.
    function historySection(body, server, ctx) {
        var section = editorSection(body, tr('LabelHistory'), 'history', false);
        var reason = make('div', 'stolon-callout-info');
        section.content.appendChild(reason);
        var fields = make('div', 'stolon-stack');
        section.content.appendChild(fields);
        var active = false;
        fields.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderOfferedUsers')));
        fields.appendChild(help(tr('HelpHistoryOffered')));
        var offeredHolder = make('div');
        fields.appendChild(offeredHolder);
        fields.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderMatchedUsers')));
        fields.appendChild(help(tr('HelpHistoryMatches')));
        var note = help(tr('StatusLoadingHistoryUsers'));
        fields.appendChild(note);
        var matchHolder = make('div', 'stolon-stack');
        fields.appendChild(matchHolder);
        var offered = null;
        var rows = null;
        var saved = server.HistoryMatches || [];

        // drawMatches
        // Draws one user picker for each user they offer, and for each user matched before that they offer no more.
        function drawMatches(theirs, users) {
            var gone = saved.filter(function (m) { return !theirs.some(function (u) { return idKey(u.Id) === idKey(m.SourceUserId); }); });
            var options = [{ value: '', text: tr('OptionNotSynced') }].concat(users.map(function (u) { return { value: idKey(u.Id), text: u.Name }; }));
            rows = theirs.concat(gone.map(function (m) { return { Id: m.SourceUserId, Name: m.SourceUserName, gone: true }; })).map(function (user) {
                var match = saved.filter(function (m) { return idKey(m.SourceUserId) === idKey(user.Id); })[0];
                var field = zooidModule.createSelectField({
                    label: user.Name,
                    help: user.gone ? tr('HistoryUserNotOffered') : '',
                    options: options,
                    value: match ? idKey(match.LocalUserId) : ''
                });
                matchHolder.appendChild(field.element);
                return { user: user, field: field };
            });
            note.textContent = theirs.length ? '' : tr('EmptyHistoryUsers');
            note.classList.toggle('stolon-hidden', theirs.length > 0);
        }

        var ready = ctx.fetchUsers().then(function (users) {
            offered = zooidModule.createCheckboxList({
                items: users,
                idKey: 'Id',
                matchKey: idKey,
                value: server.HistoryUserIds || [],
                searchKeys: ['Name'],
                emptyMessage: tr('EmptyUsers'),
                renderRow: function (user) { return { label: user.Name }; }
            });
            offeredHolder.appendChild(offered.element);
            // Nobody is asked while history sync is off here, and the matches stay as they are.
            if (!ctx.history) {
                note.classList.add('stolon-hidden');
                return null;
            }
            return ctx.theirUsers(server).then(function (theirs) { drawMatches(theirs || [], users); }, function () {
                // The matches stay as they are while the connection does not answer.
                note.textContent = tr('ErrorLoadHistoryUsers');
            });
        });

        return {
            ready: ready,
            read: function () {
                var values = {};
                if (offered) values.HistoryUserIds = offered.getValue();
                if (rows) {
                    values.HistoryMatches = rows.filter(function (row) { return row.field.getValue(); }).map(function (row) {
                        return { SourceUserId: row.user.Id, SourceUserName: row.user.Name, LocalUserId: row.field.getValue() };
                    });
                }
                return values;
            },
            valid: function () {
                var picked = (rows || []).map(function (row) { return row.field.getValue(); }).filter(Boolean);
                return !active || picked.length === new Set(picked).size;
            },
            reflect: function (mode) {
                active = ctx.history && mode === 'Sync';
                reason.textContent = active ? '' : tr(ctx.history ? 'HistoryNeedsSyncHere' : 'HistoryOffHere');
                reason.classList.toggle('stolon-hidden', active);
                fields.classList.toggle('zooid-inactive', !active);
                if (active) fields.removeAttribute('inert'); else fields.setAttribute('inert', '');
            }
        };
    }

    // buildEditor
    // Builds one connection's editor body and the reader of its values.
    //
    // Inputs
    // server [object]: The connection's entry.
    // conns [object[]]: Every connection, in rank order.
    //
    // Output
    // [object]: body, line (its status line), ready (resolves once its lists are drawn), read(), rank(), and valid().
    function buildEditor(server, conns, ctx) {
        var body = make('div', 'stolon-stack');
        var line = status();
        body.appendChild(line);

        // Manage, for a connection that names this server as its manager.
        if (ctx.manages) {
            var manage = editorSection(body, tr('ButtonManage'), 'admin_panel_settings', true);
            manage.content.appendChild(help(tr('HelpManageServer')));
            manage.content.appendChild(actionButton(tr('ButtonManage'), function () { openManaged(server.Identity.ServerId); }).element);
        }

        // General
        var general = editorSection(body, tr('General'), 'tune', true);
        var name = zooidModule.createInputField({ label: tr('LabelName'), help: tr('HelpServerName'), value: server.Name || '', placeholder: server.ServerName || server.Url || '' });
        var enabled = zooidModule.createCheckbox({ size: 'large', label: tr('OptionEnabled'), description: tr('HelpServerEnabled'), checked: server.IsEnabled !== false });
        general.content.appendChild(name.element);
        // A managed server keeps its connection to this one on and keeps its lock, so neither is offered there.
        var managerEntry = ctx.managed && server.Identity && server.Identity.ServerId === ctx.managerId;
        if (!managerEntry) general.content.appendChild(tile(enabled));
        general.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderDirection')));
        var direction = zooidModule.createChoiceGroup(null, {
            label: tr('HeaderDirection'),
            choices: [
                { value: 'Pull', name: tr('ModePull'), text: tr('HelpModePull') },
                { value: 'Push', name: tr('ModePush'), text: tr('HelpModePush') },
                { value: 'Sync', name: tr('TabSync'), text: tr('HelpModeSync') }
            ],
            value: zooidModule.modeOf(server),
            onChange: reflectDirection
        });
        general.content.appendChild(direction.element);
        general.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderSyncTypes')));
        general.content.appendChild(help(tr('HelpSyncTypes')));
        var types = make('div', 'stolon-check-tiles');
        var syncContent = zooidModule.createCheckbox({ size: 'large', label: tr('SyncTypeContent'), checked: server.SyncContent !== false });
        var syncMetadata = zooidModule.createCheckbox({ size: 'large', label: tr('LabelMetadata'), checked: server.SyncMetadata !== false });
        var syncPeople = zooidModule.createCheckbox({ size: 'large', label: tr('People'), checked: server.SyncPeople !== false });
        [syncContent, syncMetadata, syncPeople].forEach(function (f) { types.appendChild(f.element); });
        general.content.appendChild(types);
        var rank = zooidModule.createSelectField({
            label: tr('LabelRank'),
            help: tr('HelpRank'),
            options: conns.map(function (c, i) { return { value: String(i + 1), text: String(i + 1) }; }),
            value: String(conns.indexOf(server) + 1)
        });
        general.content.appendChild(rank.element);
        var rating = zooidModule.createSelectField({
            label: tr('LabelReaderRating'),
            help: tr('HelpReaderRating'),
            options: [['None', 'None'], ['Low', 'RatingLow'], ['Medium', 'RatingMedium'], ['High', 'RatingHigh']].map(function (pair) { return { value: pair[0], text: tr(pair[1]) }; }),
            value: server.ReaderRating || 'Medium'
        });
        general.content.appendChild(rating.element);
        var playsAs = zooidModule.createUserSelector({ value: server.PlaysAsUserId || '', includeEmptyOption: true, emptyLabel: tr('Default'), fetchUsers: ctx.fetchUsers });
        general.content.appendChild(labeled(tr('LabelPlaysAs'), playsAs.element, tr('HelpPlaysAsConnection')));

        // Offered libraries
        var offeredSection = editorSection(body, tr('HeaderOfferedLibraries'), 'share', false);
        offeredSection.content.appendChild(help(tr('HelpOfferedLibraries')));
        // A connection takes the default libraries set under Settings, or a list of its own.
        var offerDefault = zooidModule.createCheckbox({
            size: 'large',
            label: tr('LabelOfferDefaultLibraries'),
            description: tr('HelpOfferDefaultLibraries'),
            checked: server.OfferDefaultLibraries === true,
            onChange: reflectOffered
        });
        offeredSection.content.appendChild(tile(offerDefault));
        var offered = zooidModule.createCheckboxList({
            items: ctx.libraries,
            idKey: 'Id',
            matchKey: idKey,
            value: server.OfferedLibraryIds || [],
            searchKeys: ['Name'],
            placeholder: tr('PlaceholderSearchLibraries'),
            emptyMessage: tr('EmptyLibraries'),
            renderRow: function (lib) { return { label: lib.Name, sublabel: (lib.Locations || []).join(', ') }; }
        });
        offeredSection.content.appendChild(offered.element);

        // reflectOffered
        // Shows the connection's own list only while it does not take the default.
        function reflectOffered() {
            offered.element.classList.toggle('stolon-hidden', offerDefault.getValue());
        }
        reflectOffered();

        // History, for this server's own connections, since whose history is shared is between the two servers.
        var history = !ctx.managed ? historySection(body, server, ctx) : null;

        // Linking, for Push and Sync, since a Pull connection never links here. A holder also serves its pool cache
        // to every connection, under the same limits.
        var holder = ctx.holder;
        var linking = editorSection(body, tr('HeaderLinking'), 'link', false);
        var allowLinking = zooidModule.createCheckboxField({ label: tr('LabelAllowLinking'), help: tr('HelpAllowLinking'), checked: server.AllowLinking === true });
        linking.content.appendChild(allowLinking.element);
        // What only a link uses, shown while linking is allowed.
        var linkOnly = make('div', 'stolon-indent stolon-stack');
        linking.content.appendChild(linkOnly);
        // The limits, which a holder also holds its pool files to.
        var limits = make('div', 'stolon-stack');
        limits.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderLimits')));
        if (holder) limits.appendChild(help(tr('HelpLimitsCoverPool')));
        var maxStreams = zooidModule.createInputField({ label: tr('LabelLinkStreamsAtOnce'), help: tr('HelpLinkMaxStreams'), type: 'number', min: 0, max: 1000, value: String(server.LinkMaxStreams || 0) });
        var honor = zooidModule.createCheckboxField({ label: tr('LabelHonorBitrateLimit'), help: tr('HelpHonorBitrateLimit'), checked: server.LinkHonorBitrateLimit === true });
        var speed = zooidModule.createInputField({ label: tr('LabelLinkSpeed'), help: tr('HelpLinkSpeed'), type: 'number', min: 0, max: 100000, value: String(server.LinkStreamSpeedMbps || 0) });
        var scheduled = zooidModule.createInputField({ label: tr('LabelScheduledLinkSpeed'), help: tr('HelpScheduledLinkSpeed'), type: 'number', min: 0, max: 100000, value: String(server.LinkScheduledStreamSpeedMbps || 0) });
        var compatibility = zooidModule.createSelectField({
            label: tr('LabelCompatibilityMode'),
            help: tr('HelpLinkCompatibilitySource'),
            options: [{ value: 'Disabled', text: tr('Disabled') }, { value: 'Enabled', text: tr('OptionEnabled') }],
            value: server.LinkCompatibility === true ? 'Enabled' : 'Disabled'
        });
        linkOnly.appendChild(honor.element);
        linkOnly.appendChild(compatibility.element);
        [maxStreams, speed, scheduled].forEach(function (f) { limits.appendChild(f.element); });
        linking.content.appendChild(limits);
        allowLinking.input.addEventListener('change', reflectLinking);

        // Addresses
        var addresses = editorSection(body, tr('LabelServerUrls'), 'lan', false);
        var url = zooidModule.createInputField({ label: tr('LabelServerUrl'), help: tr('HelpServerUrl'), type: 'url', value: server.Url || '', placeholder: 'https://jellyfin.example.com' });
        var privateNetwork = zooidModule.createCheckboxField({ label: tr('LabelAllowPrivateNetwork'), help: tr('HelpAllowPrivateNetwork'), checked: server.AllowPrivateNetwork !== false });
        addresses.content.appendChild(url.element);
        addresses.content.appendChild(privateNetwork.element);
        addresses.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderAlternativeUrls')));
        addresses.content.appendChild(help(tr('HelpAlternativeUrls')));
        var alternatives = zooidModule.createRepeater({
            fields: [
                { key: 'Url', label: tr('LabelServerUrl'), type: 'text', placeholder: 'https://10.0.0.2:8096', required: true },
                { key: 'AllowPrivateNetwork', label: tr('LabelAllowPrivateNetwork'), type: 'toggle' }
            ],
            value: (server.AlternativeUrls || []).map(function (a) { return { Url: a.Url || '', AllowPrivateNetwork: !!a.AllowPrivateNetwork }; }),
            reorder: true,
            addText: tr('ButtonAddUrl'),
            emptyText: tr('EmptyAlternativeUrls'),
            newItem: function () { return { Url: '', AllowPrivateNetwork: false }; }
        });
        addresses.content.appendChild(alternatives.element);
        var lock = zooidModule.createStringList({
            values: server.AddressLock || [],
            placeholder: '203.0.113.0/24',
            inputLabel: tr('LabelAddressLock'),
            emptyText: tr('EmptyAddressLock'),
            validate: function (value) { return lockEntryValid(value) ? '' : tr('ErrorAddressLockEntry'); }
        });
        if (!managerEntry) addresses.content.appendChild(labeled(tr('LabelAddressLock'), lock.element, tr('HelpAddressLock')));
        var lastCall = (ctx.managed ? [] : (overview.Connections || [])).filter(function (r) { return r.ServerId === server.Identity.ServerId; })[0];
        if (lastCall && lastCall.LastCallerAddress) {
            var when = shared.formatRelativeTime(new Date(lastCall.LastCalledUnix * 1000));
            addresses.content.appendChild(help(format(lastCall.LastCallRefused ? 'LastCalledFromRefused' : 'LastCalledFrom', lastCall.LastCallerAddress, when)));
        }

        // Library mappings, drawn once the libraries that connection offers arrive.
        var mappingsSection = editorSection(body, tr('HeaderLibraryMappings'), 'video_library', false);
        mappingsSection.content.appendChild(help(tr('HelpLibraryMappings')));
        var mappingsNote = help(tr('StatusLoadingLibraries'));
        mappingsSection.content.appendChild(mappingsNote);
        var mappings = null;
        var theirs = [];
        // A failed read offers a retry, so a connection that was slow to answer does not need the editor reopened.
        var retry = actionButton(tr('ButtonTryAgain'), function () { retry.element.remove(); mappingsNote.textContent = tr('StatusLoadingLibraries'); loadLibraries(); });
        function loadLibraries() {
            return ctx.theirLibraries(server).then(function (libraries) {
                theirs = (libraries || []).map(function (l) { return { Id: l.Id, Name: l.Name, Locations: l.Locations || [] }; });
                mappingsNote.remove();
                retry.element.remove();
                // Each card's Their folders, in card order, so each follows the library its card picks.
                var folderPickers = [];
                function locationsOf(libraryId) {
                    var lib = findLibrary(theirs, libraryId);
                    return lib ? (lib.Locations || []) : [];
                }
                function sourceFolders(value, change) {
                    var index = folderPickers.length;
                    var rows = mappingRows(server.LibraryMappings);
                    var holder = make('div', null);
                    var shownFor = null;
                    var list = null;
                    var locations = [];
                    // The card's value is the folders left out, so every folder their library adds starts ticked.
                    var excluded = (value || []).slice();
                    function ticked() {
                        return locations.filter(function (f) { return excluded.indexOf(f) < 0; });
                    }
                    function showFor(libraryId) {
                        if (shownFor === libraryId && list) return;
                        // A new library starts with nothing left out.
                        if (shownFor !== null) excluded = [];
                        locations = locationsOf(libraryId);
                        shownFor = libraryId;
                        if (list) list.destroy();
                        holder.textContent = '';
                        list = zooidModule.createCheckboxList({
                            items: locations.map(function (f) { return { Id: f, Name: f }; }),
                            idKey: 'Id',
                            value: ticked(),
                            search: false,
                            emptyMessage: tr('EmptyTheirFolders'),
                            renderRow: function (f) { return { label: f.Name }; },
                            onChange: function (ids) {
                                excluded = locations.filter(function (f) { return (ids || []).indexOf(f) < 0; });
                                change();
                            }
                        });
                        holder.appendChild(list.element);
                    }
                    var picker = {
                        element: holder,
                        input: null,
                        showFor: showFor,
                        getValue: function () { return excluded.slice(); },
                        setValue: function (v) { excluded = (v || []).slice(); if (list) list.setValue(ticked()); },
                        destroy: function () {
                            if (list) list.destroy();
                            folderPickers = folderPickers.filter(function (p) { return p !== picker; });
                        }
                    };
                    folderPickers.push(picker);
                    showFor(rows[index] ? rows[index].SourceLibraryId : '');
                    return picker;
                }
                mappings = zooidModule.createRepeater({
                    onChange: function (items) {
                        (items || []).forEach(function (item, i) { if (folderPickers[i]) folderPickers[i].showFor(item.SourceLibraryId || ''); });
                    },
                    layout: 'card',
                    titleText: '{SourceLibraryId}',
                    addText: tr('ButtonAddLibraryMapping'),
                    emptyText: tr('EmptyLibraryMappings'),
                    value: mappingRows(server.LibraryMappings),
                    newItem: function () { return { IsEnabled: true, LocalFolders: [], ExcludedSourceFolders: [], SplitRule: 'Balanced', VersionRule: 'HighestQuality', VersionsPerTitle: '0', FilterMode: 'AllowAll', FilteredItems: [] }; },
                    fields: [
                        { key: 'SourceLibraryId', label: tr('LabelTheirLibrary'), type: 'select', required: true, options: theirs.map(function (l) { return { value: l.Id, label: l.Name }; }) },
                        { key: 'LocalLibraryId', label: tr('LabelLocalLibrary'), type: 'select', required: true, options: ctx.libraries.map(function (l) { return { value: l.Id, label: l.Name }; }) },
                        { key: 'ExcludedSourceFolders', label: tr('LabelTheirFolders'), type: 'custom', render: function (value, change) { return sourceFolders(value, change); } },
                        { key: 'LocalFolders', label: tr('LabelLocalFolders'), type: 'custom', render: function (value, change) {
                            var list = zooidModule.createStringList({ values: value || [], reorder: true, placeholder: '/media/movies', inputLabel: tr('LabelLocalFolders'), emptyText: tr('EmptyLocalFolders'), onChange: function () { change(); } });
                            return { element: list.element, input: null, getValue: list.getValue, setValue: list.setValue, destroy: list.destroy };
                        } },
                        { key: 'SplitRule', label: tr('LabelSplitRule'), type: 'select', options: choices(SPLIT_RULES, ['SplitRuleBalanced', 'SplitRuleFillInOrder']), visible: function (item) { return (item.LocalFolders || []).length > 1; } },
                        { key: 'VersionRule', label: tr('LabelVersionRule'), type: 'select', options: choices(VERSION_RULES, ['VersionRuleHighestQuality', 'VersionRuleSmallest', 'OptionNewest', 'OptionRanked', 'VersionRuleKeepWhatIHave']) },
                        { key: 'VersionsPerTitle', label: tr('LabelVersionsPerTitle'), type: 'select', options: [{ value: '0', label: tr('VersionsAsTheyCame') }].concat([1, 2, 3, 4, 5].map(function (n) { return { value: String(n), label: String(n) }; })) },
                    ].concat(ctx.managed ? [
                        { key: 'StorageMode', label: tr('TabStorage'), type: 'select', options: [{ value: 'Copy', label: tr('Copy') }, { value: 'Link', label: tr('StorageModeLink') }] }
                    ] : []).concat([
                        { key: 'IsEnabled', label: '', type: 'custom', render: function (value, change) {
                            var box = zooidModule.createCheckbox({ size: 'large', label: tr('OptionEnabled'), checked: value !== false, onChange: function () { change(); } });
                            return { element: tile(box), input: box.input, getValue: box.getValue, setValue: box.setValue, destroy: box.destroy };
                        } }
                    ])
                });
                var cards = make('div', 'zooid-mapping-cards');
                cards.appendChild(mappings.element);
                mappingsSection.content.appendChild(cards);
            }, function () {
                mappingsNote.textContent = tr('ErrorLoadTheirLibraries');
                mappingsSection.content.appendChild(retry.element);
            });
        }
        var ready = loadLibraries();

        // Introduce, to every other connection.
        var others = conns.filter(function (c) { return c !== server; });
        var introduce = editorSection(body, tr('ButtonIntroduce'), 'handshake', false);
        introduce.content.appendChild(help(tr('HelpIntroduce')));
        var introduceTo = zooidModule.createSelectField({
            label: tr('LabelIntroduceTo'),
            options: others.map(function (c) { return { value: c.Identity.ServerId, text: shared.serverDisplayName(c) }; })
        });
        introduce.content.appendChild(introduceTo.element);
        introduce.content.appendChild(actionButton(tr('ButtonIntroduce'), function (button, introduceLine) {
            button.disabled = true;
            apiRequest('Connections/Introduce', 'POST', { ServerId: server.Identity.ServerId, ToServerId: introduceTo.getValue() }).then(function (result) {
                reportResult(introduceLine, result, tr('ErrorIntroduce'));
            }, function () {
                shared.setStatus(introduceLine, tr('ErrorIntroduce'), true, { timeout: 0 });
            }).then(function () { button.disabled = false; });
        }).element);
        introduce.element.classList.toggle('stolon-hidden', others.length === 0 || ctx.managed);

        // reflectDirection
        // Shows Linking for Push and Sync only, and opens History for Sync.
        function reflectDirection() {
            var pull = (direction.get() || 'Pull') === 'Pull';
            linking.element.classList.toggle('stolon-hidden', pull && !holder);
            allowLinking.element.classList.toggle('stolon-hidden', pull);
            if (history) history.reflect(direction.get() || 'Pull');
            reflectLinking();
        }

        // reflectLinking
        // Shows what only a link uses while linking is allowed, and the limits then too, or always on a holder.
        function reflectLinking() {
            var pull = (direction.get() || 'Pull') === 'Pull';
            var links = !pull && allowLinking.getValue();
            linkOnly.classList.toggle('stolon-hidden', !links);
            limits.classList.toggle('stolon-hidden', !links && !holder);
        }

        // End the connection: what the two buttons at the bottom do.
        if (!ctx.managed) {
            var ending = editorSection(body, tr('HeaderEndConnection'), 'link_off', false);
            ending.content.appendChild(help(tr('HelpEndConnection')));
        }

        reflectDirection();
        reflectLinking();

        // count
        // Reads a number field, never below 0.
        function count(field) {
            return Math.max(0, parseInt(field.getValue(), 10) || 0);
        }

        return {
            body: body,
            line: line,
            ready: Promise.all([ready, playsAs.ready, offered.ready, history && history.ready]),
            rank: function () { return parseInt(rank.getValue(), 10) || 1; },
            valid: function () {
                if (history && !history.valid()) {
                    shared.setStatus(line, tr('ErrorHistoryUserTwice'), true, { timeout: 0 });
                    return false;
                }
                return alternatives.isValid() && (!mappings || mappings.isValid());
            },
            read: function () {
                var values = {
                    Name: name.getValue().trim(),
                    IsEnabled: enabled.getValue(),
                    Mode: direction.get() || 'Pull',
                    SyncContent: syncContent.getValue(),
                    SyncMetadata: syncMetadata.getValue(),
                    SyncPeople: syncPeople.getValue(),
                    ReaderRating: rating.getValue() || 'Medium',
                    PlaysAsUserId: playsAs.getValue() || '',
                    OfferDefaultLibraries: offerDefault.getValue(),
                    OfferedLibraryIds: offerDefault.getValue() ? (ctx.defaultOffered || []) : offered.getValue(),
                    AllowLinking: allowLinking.getValue(),
                    LinkMaxStreams: count(maxStreams),
                    LinkHonorBitrateLimit: honor.getValue(),
                    LinkCompatibility: compatibility.getValue() === 'Enabled',
                    LinkStreamSpeedMbps: count(speed),
                    LinkScheduledStreamSpeedMbps: count(scheduled),
                    Url: url.getValue().trim(),
                    AllowPrivateNetwork: privateNetwork.getValue(),
                    AlternativeUrls: alternatives.getValue().map(function (a) {
                        return { Url: String(a.Url || '').trim(), AllowPrivateNetwork: !!a.AllowPrivateNetwork };
                    }).filter(function (a) { return a.Url; }),
                    AddressLock: lock.getValue()
                };
                // Mappings are written only once drawn, so a connection that did not answer keeps the ones it has.
                if (history) Object.assign(values, history.read());
                if (mappings) values.LibraryMappings = mappingsToSave(mappings.getValue(), theirs, ctx.libraries);
                return values;
            }
        };
    }

    // bindPage
    // Wires the page's two buttons. Stolon calls it once, the first time the page shows.
    function bindPage() {
        view.querySelector('#btnMakeJoinCode').addEventListener('click', openMakeCode);
        view.querySelector('#btnUseCode').addEventListener('click', openUseCode);
    }
}
