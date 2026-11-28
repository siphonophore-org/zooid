// zooid_connections.js
// The Connections tool: this server's identity and addresses, join codes, what waits, the connections with their
// editor, and the block list.

import * as zooidModule from './configurationpage?name=zooid_shared.js';

// The names of the enums the page reads and writes, in their numeric order.
export var ROLES = ['Server', 'Depot'];
export var DIRECTIONS = ['Pull', 'Push', 'Sync'];
export var READER_RATINGS = ['None', 'Low', 'Medium', 'High'];
export var SPLIT_RULES = ['Balanced', 'FillInOrder'];
export var VERSION_RULES = ['HighestQuality', 'Smallest', 'Newest', 'Ranked', 'KeepWhatIHave'];

// enumName
// Reads an enum the config holds as its name or its number.
//
// Inputs
// value [string|number]: The stored value.
// names [string[]]: The enum's names, in numeric order.
// fallback [string]: The name for a value that is neither.
//
// Output
// [string]: The name.
export function enumName(value, names, fallback) {
    if (typeof value === 'number' && names[value]) return names[value];
    return names.indexOf(value) >= 0 ? value : fallback;
}

// idKey
// Writes an id the one way, without dashes and in lowercase, so two spellings of one id match.
//
// Inputs
// id [string]: The id.
//
// Output
// [string]: The id as a key.
export function idKey(id) {
    return String(id || '').replace(/-/g, '').toLowerCase();
}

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

// pendingRows
// Lists the joins and introductions to show, leaving out ignored ones unless asked.
//
// Inputs
// pending [object[]]: The overview's Pending rows.
// showIgnored [boolean]: Whether ignored rows show.
//
// Output
// [object[]]: The rows, each with a Key that names it.
export function pendingRows(pending, showIgnored) {
    return (pending || []).filter(function (p) { return showIgnored || !p.Ignored; }).map(function (p) {
        return Object.assign({ Key: p.Kind + ':' + p.ServerId + ':' + (p.IntroducerId || '') }, p);
    });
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
        return Object.assign({}, m, {
            IsEnabled: m.IsEnabled !== false,
            SplitRootPaths: (m.SplitRootPaths || []).slice(),
            SplitRule: enumName(m.SplitRule, SPLIT_RULES, 'Balanced'),
            VersionRule: enumName(m.VersionRule, VERSION_RULES, 'HighestQuality'),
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
// library filter and Always keep picks, which name items of the library it left.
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
        var split = (row.SplitRootPaths || []).map(function (p) { return String(p).trim(); }).filter(Boolean);
        mapping.IsEnabled = row.IsEnabled !== false;
        mapping.SourceLibraryName = their ? their.Name : (row.SourceLibraryName || '');
        if (their && (moved || !row.SourceRootPath)) mapping.SourceRootPath = (their.Locations || [])[0] || '';
        mapping.LocalLibraryName = local ? local.Name : (row.LocalLibraryName || '');
        mapping.LocalRootPath = String(row.LocalRootPath || '').trim() || (local && (local.Locations || [])[0]) || '';
        mapping.SplitRootPaths = split.length ? split : null;
        mapping.SplitRule = enumName(row.SplitRule, SPLIT_RULES, 'Balanced');
        mapping.VersionRule = enumName(row.VersionRule, VERSION_RULES, 'HighestQuality');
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
// Builds the Connections page. It draws each section once, fills them from the config and the overview each time the
// page shows, and opens one connection at a time in an editor sidecar.
//
// Inputs
// view [HTMLElement]: The page the dashboard passes to the controller.
export default function (view) {
    'use strict';

    var make = zooidModule.make;
    var made = zooidModule.createZooidPage(view, { page: 'zooid_connections', bind: function () { bindPage(); }, load: function () { load(); }, onHide: function () { closeEditor(); } });
    var shared = made.shared;
    var saveBars = zooidModule.createSaveBars(made.page);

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

    // labeled
    // Puts a label over a component that has none of its own, and its description under it.
    //
    // Inputs
    // label [string]: The label.
    // control [HTMLElement]: The component's element.
    // text [string]: The description, or nothing.
    //
    // Output
    // [HTMLElement]: The field.
    function labeled(label, control, text) {
        var box = make('div', 'inputContainer');
        var input = control.querySelector('input, select');
        if (input && !input.id) input.id = 'zooid-' + zooidModule.generateGuid({ compact: true });
        box.appendChild(make('label', 'inputLabel', input ? { for: input.id } : null, label));
        box.appendChild(control);
        if (text) box.appendChild(help(text));
        return box;
    }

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

    // rowButton
    // Builds an icon button for a table row.
    function rowButton(icon, label, onClick) {
        var button = make('button', 'stolon-row-btn', { is: 'emby-button', type: 'button', title: label, 'aria-label': label });
        button.appendChild(make('span', 'material-icons', { 'aria-hidden': 'true' }, icon));
        button.addEventListener('click', function () { onClick(button); });
        return button;
    }

    // cell
    // Wraps nodes in one table cell.
    function cell(nodes) {
        var box = make('div');
        nodes.forEach(function (node) { box.appendChild(node); });
        return box;
    }

    // badge
    // Builds a badge node from shared.badge.
    function badge(color, label) {
        var box = make('span');
        box.innerHTML = shared.badge(color, label);
        return box.firstChild || box;
    }

    // mono
    // Builds text in the mono font, for IDs and fingerprints.
    function mono(text) {
        return make('span', 'stolon-mono', null, text || '');
    }

    // section
    // Adds one section to the page.
    //
    // Inputs
    // title [string]: Its title.
    // icon [string]: Its Material icon.
    // fixed [boolean]: Whether it is always open.
    //
    // Output
    // [object]: handle is the section, content its body.
    function section(title, icon, fixed) {
        var content = make('div', 'zooid-settings-group');
        var handle = zooidModule.createCollapsibleSection({ title: title, icon: icon, content: content, collapsed: !fixed, collapsible: !fixed });
        view.querySelector('#connectionsSections').appendChild(handle.element);
        return { handle: handle, content: content };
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

    // buildThisServer
    // Builds This server: the fingerprint, the role, its addresses, the Plays as user, and the manager, with a Save Bar.
    function buildThisServer() {
        var s = section(tr('HeaderThisServer'), 'dns', false);
        ui.thisServer = s.handle;
        ui.fingerprint = zooidModule.createCopyField({ label: tr('LabelFingerprint') });
        s.content.appendChild(labeled(tr('LabelFingerprint'), ui.fingerprint.element, tr('HelpFingerprint')));
        ui.role = zooidModule.createSelectField({
            label: tr('LabelRole'),
            help: tr('HelpRole'),
            options: [{ value: 'Server', text: tr('TabServer') }, { value: 'Depot', text: tr('RoleDepot') }]
        });
        s.content.appendChild(ui.role.element);
        ui.ownUrls = zooidModule.createStringList({
            reorder: true,
            placeholder: 'https://jellyfin.example.com',
            inputLabel: tr('LabelServerUrls'),
            emptyText: tr('EmptyServerUrls'),
            onChange: function () { if (ui.serverBar) saveBars.markDirty(ui.serverBar); }
        });
        s.content.appendChild(labeled(tr('LabelServerUrls'), ui.ownUrls.element, tr('HelpServerUrls')));
        ui.playsAs = zooidModule.createUserSelector({
            includeEmptyOption: true,
            emptyLabel: tr('None'),
            fetchUsers: fetchUsers,
            onChange: function () { if (ui.serverBar) saveBars.markDirty(ui.serverBar); }
        });
        s.content.appendChild(labeled(tr('LabelPlaysAs'), ui.playsAs.element, tr('HelpPlaysAs')));
        ui.manager = zooidModule.createSelectField({ label: tr('LabelManager'), help: tr('HelpManager'), options: [] });
        s.content.appendChild(ui.manager.element);
        ui.serverBar = saveBars.add(s.content, {
            savedText: tr('ToastThisServerSaved'),
            failedText: tr('ErrorThisServerSave'),
            onSave: saveThisServer
        });
    }

    // saveThisServer
    // Saves This server's fields.
    //
    // Output
    // [Promise]: Resolves once saved.
    function saveThisServer() {
        var values = {
            Role: ui.role.getValue() || 'Server',
            OwnUrls: ui.ownUrls.getValue(),
            PlaysAsUserId: ui.playsAs.getValue() || '',
            ManagerServerId: ui.manager.getValue() || ''
        };
        return shared.saveConfigWith(function (fresh) {
            Object.keys(values).forEach(function (field) { fresh[field] = values[field]; });
        }).then(function (saved) {
            config = saved;
            renderThisServer();
        });
    }

    // buildCodes
    // Builds Join codes: the form that makes a code, the code once made, and the table of open codes.
    function buildCodes() {
        var s = section(tr('HeaderJoinCodes'), 'key', false);
        s.content.appendChild(help(tr('HelpJoinCodes')));
        ui.codeUrl = zooidModule.createInputField({ label: tr('LabelServerUrl'), help: tr('HelpCodeServerUrl'), placeholder: 'https://jellyfin.example.com' });
        s.content.appendChild(ui.codeUrl.element);
        ui.acceptOnUse = zooidModule.createCheckboxField({ label: tr('LabelAcceptOnUse'), help: tr('HelpAcceptOnUse'), checked: true });
        s.content.appendChild(ui.acceptOnUse.element);
        s.content.appendChild(actionButton(tr('ButtonMakeJoinCode'), makeCode).element);
        ui.madeCode = zooidModule.createCopyField({ label: tr('LabelJoinCode'), wrap: true });
        ui.madeCodeField = labeled(tr('LabelJoinCode'), ui.madeCode.element, tr('HelpMadeCode'));
        ui.madeCodeField.classList.add('stolon-hidden');
        s.content.appendChild(ui.madeCodeField);
        s.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderOpenCodes')));
        ui.codes = zooidModule.createDataTable({
            label: tr('HeaderOpenCodes'),
            rowKey: 'CodeId',
            rows: [],
            emptyText: tr('EmptyJoinCodes'),
            columns: [
                { key: 'CodeId', label: tr('LabelCode'), render: function (row) { return mono(row.CodeId); } },
                { key: 'ExpiresUnix', label: tr('LabelExpires'), render: function (row) { return shared.formatDate(new Date(row.ExpiresUnix * 1000)); } },
                { key: 'AcceptOnUse', label: tr('LabelAcceptOnUse'), render: function (row) { return row.AcceptOnUse ? tr('Yes') : tr('No'); } },
                { key: 'Used', label: tr('LabelUsed'), render: function (row) { return row.Used ? tr('Yes') : tr('No'); } },
                { key: 'actions', label: '', sortable: false, align: 'end', render: function (row) { return rowButton('delete', tr('ButtonWithdraw'), function () { withdrawCode(row); }); } }
            ]
        });
        s.content.appendChild(ui.codes.element);
    }

    // makeCode
    // Makes a join code and shows it to copy.
    function makeCode(button, line) {
        button.disabled = true;
        apiRequest('Connections/Codes', 'POST', { Url: ui.codeUrl.getValue().trim() || null, AcceptOnUse: ui.acceptOnUse.getValue() }).then(function (result) {
            if (!result || result.Status !== 200) {
                shared.setStatus(line, (result && result.Message) || tr('ErrorMakeJoinCode'), true, { timeout: 0 });
                return;
            }
            ui.madeCode.setValue(result.Message);
            ui.madeCodeField.classList.remove('stolon-hidden');
            shared.setStatus(line, tr('ToastJoinCodeMade'), false);
            return reloadOverview();
        }, function () {
            shared.setStatus(line, tr('ErrorMakeJoinCode'), true, { timeout: 0 });
        }).then(function () { button.disabled = false; });
    }

    // withdrawCode
    // Withdraws an open join code, so it can no longer be used.
    function withdrawCode(row) {
        apiRequest('Connections/Codes/' + encodeURIComponent(row.CodeId), 'DELETE').then(function () {
            shared.setStatus('connectionsStatus', tr('ToastJoinCodeWithdrawn'), false);
            return reloadOverview();
        }, function () {
            shared.setStatus('connectionsStatus', tr('ErrorWithdrawJoinCode'), true, { timeout: 10000 });
        });
    }

    // buildUseCode
    // Builds Use a code: the pasted code, whether its address may be private, and Join.
    function buildUseCode() {
        var s = section(tr('HeaderUseCode'), 'login', false);
        s.content.appendChild(help(tr('HelpUseCode')));
        ui.useCode = zooidModule.createInputField({ label: tr('LabelJoinCode') });
        s.content.appendChild(ui.useCode.element);
        ui.useCodePrivate = zooidModule.createCheckboxField({ label: tr('LabelAllowPrivateNetwork'), help: tr('HelpCodePrivateNetwork') });
        s.content.appendChild(ui.useCodePrivate.element);
        s.content.appendChild(actionButton(tr('ButtonJoin'), useCode).element);
        s.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderStartedJoins')));
        s.content.appendChild(help(tr('HelpStartedJoins')));
        ui.outgoing = zooidModule.createDataTable({
            label: tr('HeaderStartedJoins'),
            rowKey: 'ServerId',
            rows: [],
            emptyText: tr('EmptyStartedJoins'),
            columns: [
                { key: 'Url', label: tr('LabelServerUrl') },
                { key: 'Fingerprint', label: tr('LabelFingerprint'), render: function (row) { return mono(row.Fingerprint); } },
                { key: 'LastAnswer', label: tr('LabelLastAnswer') },
                { key: 'ExpiresUnix', label: tr('LabelExpires'), render: function (row) { return shared.formatDate(new Date(row.ExpiresUnix * 1000)); } },
                { key: 'actions', label: '', sortable: false, align: 'end', render: function (row) {
                    return cell([
                        rowButton('refresh', tr('ButtonTryAgain'), function () { retryJoin(row); }),
                        rowButton('delete', tr('ButtonWithdraw'), function () { withdrawJoin(row); })
                    ]);
                } }
            ]
        });
        s.content.appendChild(ui.outgoing.element);
    }

    // retryJoin
    // Tries again a join this server started.
    function retryJoin(row) {
        apiRequest('Connections/Outgoing/' + encodeURIComponent(row.ServerId) + '/Retry', 'POST').then(function (result) {
            reportResult('connectionsStatus', result, tr('ErrorJoin'));
            return load();
        }, function () {
            shared.setStatus('connectionsStatus', tr('ErrorJoin'), true, { timeout: 10000 });
        });
    }

    // withdrawJoin
    // Stops a join this server started.
    function withdrawJoin(row) {
        apiRequest('Connections/Outgoing/' + encodeURIComponent(row.ServerId), 'DELETE').then(function () {
            shared.setStatus('connectionsStatus', tr('ToastJoinWithdrawn'), false);
            return reloadOverview();
        }, function () {
            shared.setStatus('connectionsStatus', tr('ErrorWithdrawJoin'), true, { timeout: 10000 });
        });
    }

    // useCode
    // Joins the server whose code was pasted.
    function useCode(button, line) {
        var code = ui.useCode.getValue().trim();
        if (!code) {
            shared.setStatus(line, tr('ErrorEnterJoinCode'), true);
            return;
        }
        button.disabled = true;
        apiRequest('Connections/Join', 'POST', { Code: code, AllowPrivateNetwork: ui.useCodePrivate.getValue() }).then(function (result) {
            if (reportResult(line, result, tr('ErrorJoin'))) ui.useCode.setValue('');
            return load();
        }, function () {
            shared.setStatus(line, tr('ErrorJoin'), true, { timeout: 0 });
        }).then(function () { button.disabled = false; });
    }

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
        var sizing = cfg.LinkCacheSizing;
        if (sizing === null || sizing === undefined) return cfg.LinkCacheSizeGb > 0;
        return sizing !== 'Off' && sizing !== 0;
    }

    // KINDS
    // The label and color of each kind of waiting row.
    var KINDS = {
        Join: { key: 'ButtonJoin', color: 'blue' },
        IntroduceAsk: { key: 'KindIntroductionAsk', color: 'purple' },
        Introduction: { key: 'KindIntroduction', color: 'purple' }
    };

    // buildWaiting
    // Builds Waiting: the joins and introductions this server has not answered, with Accept, Reject, and Ignore.
    function buildWaiting() {
        var s = section(tr('HeaderWaiting'), 'pending_actions', true);
        ui.waiting = s.handle;
        s.content.appendChild(help(tr('HelpWaiting')));
        ui.showIgnored = zooidModule.createCheckboxField({ label: tr('LabelShowIgnored') });
        ui.showIgnored.input.addEventListener('change', renderWaiting);
        s.content.appendChild(ui.showIgnored.element);
        ui.pending = zooidModule.createDataTable({
            label: tr('HeaderWaiting'),
            rowKey: 'Key',
            rows: [],
            emptyText: tr('EmptyWaiting'),
            columns: [
                { key: 'Name', label: tr('TabServer') },
                { key: 'Fingerprint', label: tr('LabelFingerprint'), render: function (row) { return mono(row.Fingerprint); } },
                { key: 'Kind', label: tr('LabelType'), render: function (row) {
                    var kind = KINDS[row.Kind] || KINDS.Join;
                    var parts = [badge(kind.color, tr(kind.key))];
                    if (row.Ignored) parts.push(badge('gray', tr('StatusIgnored')));
                    return cell(parts);
                } },
                { key: 'IntroducerName', label: tr('LabelIntroducedBy') },
                { key: 'ArrivedUnix', label: tr('LabelArrived'), render: function (row) { return shared.formatRelativeTime(new Date(row.ArrivedUnix * 1000)); } },
                { key: 'actions', label: '', sortable: false, align: 'end', render: function (row) {
                    return cell([
                        rowButton('check', tr('ButtonAccept'), function () { answer(row, 'Accept'); }),
                        rowButton('close', tr('ButtonReject'), function () { answer(row, 'Reject'); }),
                        row.Ignored
                            ? rowButton('visibility', tr('ButtonShowAgain'), function () { answer(row, 'Ignore', false); })
                            : rowButton('visibility_off', tr('ButtonIgnore'), function () { answer(row, 'Ignore', true); })
                    ]);
                } }
            ]
        });
        s.content.appendChild(ui.pending.element);
    }

    // renderWaiting
    // Fills Waiting, and hides it while nothing waits.
    function renderWaiting() {
        var all = (overview && overview.Pending) || [];
        ui.waiting.element.classList.toggle('stolon-hidden', all.length === 0);
        ui.showIgnored.element.classList.toggle('stolon-hidden', !all.some(function (p) { return p.Ignored; }));
        ui.pending.setRows(pendingRows(all, ui.showIgnored.getValue()));
    }

    // answer
    // Accepts, rejects, or ignores one waiting join or introduction.
    //
    // Inputs
    // row [object]: The Pending row.
    // verb [string]: Accept, Reject, or Ignore.
    // ignored [boolean]: For Ignore, whether to hide or show it again.
    function answer(row, verb, ignored) {
        var done = { Accept: 'ToastAccepted', Reject: 'ToastRejected', Ignore: ignored ? 'ToastIgnored' : 'ToastShownAgain' }[verb];
        apiRequest(pendingRoute(row, verb, ignored), 'POST').then(function (result) {
            if (verb === 'Accept') reportResult('connectionsStatus', result, tr('ErrorAnswer'));
            else shared.setStatus('connectionsStatus', tr(done), false);
            return load();
        }, function () {
            shared.setStatus('connectionsStatus', tr('ErrorAnswer'), true, { timeout: 10000 });
        });
    }

    // buildConnections
    // Builds Connections: the table of connections, each opening in its editor.
    function buildConnections() {
        var s = section(tr('TabConnections'), 'hub', true);
        ui.connections = zooidModule.createDataTable({
            label: tr('TabConnections'),
            rowKey: 'ServerId',
            rows: [],
            emptyText: tr('EmptyConnections'),
            onOpen: function (row) { openEditor(row.ServerId); },
            columns: [
                { key: 'Name', label: tr('LabelName') },
                { key: 'Fingerprint', label: tr('LabelFingerprint'), render: function (row) { return mono(row.Fingerprint); } },
                { key: 'Role', label: tr('LabelRole'), render: function (row) {
                    var parts = [make('span', null, null, row.Role === 'Depot' ? tr('RoleDepot') : tr('TabServer'))];
                    if (row.IsManager) parts.push(badge('blue', tr('LabelManager')));
                    return cell(parts);
                } },
                { key: 'Url', label: tr('LabelServerUrl'), render: function (row) { return mono(row.Url); } },
                { key: 'Direction', label: tr('HeaderDirection'), render: function (row) { return directionName(row.Direction); } },
                { key: 'Enabled', label: tr('HeaderStatus'), render: function (row) {
                    return row.Enabled ? badge('green', tr('OptionEnabled')) : badge('gray', tr('Disabled'));
                } }
            ]
        });
        s.content.appendChild(ui.connections.element);
    }

    // directionName
    // Names a Direction in the viewer's language.
    function directionName(mode) {
        var name = enumName(mode, DIRECTIONS, 'Pull');
        return tr(name === 'Push' ? 'ModePush' : name === 'Sync' ? 'TabSync' : 'ModePull');
    }

    // buildBlocked
    // Builds Blocked servers: the server IDs this server refuses, each with Unblock.
    function buildBlocked() {
        var s = section(tr('HeaderBlocked'), 'block', false);
        ui.blockedSection = s.handle;
        s.content.appendChild(help(tr('HelpBlocked')));
        ui.blocked = zooidModule.createDataTable({
            label: tr('HeaderBlocked'),
            rowKey: 'ServerId',
            rows: [],
            columns: [
                { key: 'ServerId', label: tr('LabelServerId'), render: function (row) { return mono(row.ServerId); } },
                { key: 'actions', label: '', sortable: false, align: 'end', render: function (row) {
                    return rowButton('lock_open', tr('ButtonUnblock'), function () { setBlocked(row.ServerId, false); });
                } }
            ]
        });
        s.content.appendChild(ui.blocked.element);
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

    // renderThisServer
    // Fills This server's fields from the config.
    function renderThisServer() {
        var conns = connectionsOf(config);
        ui.role.setValue(enumName(config.Role, ROLES, 'Server'));
        ui.ownUrls.setValue(config.OwnUrls || []);
        ui.playsAs.ready.then(function () { ui.playsAs.setValue(config.PlaysAsUserId || ''); saveBars.clean(); });
        ui.manager.setOptions([{ value: '', text: tr('None') }].concat(conns.map(function (c) {
            return { value: c.Identity.ServerId, text: shared.serverDisplayName(c) };
        })), config.ManagerServerId || '');
        ui.codeUrl.input.placeholder = (config.OwnUrls || [])[0] || 'https://jellyfin.example.com';
    }

    // renderOverview
    // Fills what the overview holds: the fingerprint, the open codes, what waits, the connections, and the block list.
    function renderOverview() {
        ui.fingerprint.setValue(overview.Fingerprint || '');
        ui.codes.setRows(overview.Codes || []);
        ui.outgoing.setRows(overview.Outgoing || []);
        renderWaiting();
        ui.connections.setRows(overview.Connections || []);
        var blocked = (overview.Blocked || []).map(function (id) { return { ServerId: id }; });
        ui.blockedSection.element.classList.toggle('stolon-hidden', blocked.length === 0);
        ui.blocked.setRows(blocked);
    }

    // reloadOverview
    // Reads the overview again and redraws what it fills, leaving This server's fields as they are.
    function reloadOverview() {
        return apiRequest('Connections', 'GET').then(function (answer) {
            overview = answer || {};
            renderOverview();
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
            renderThisServer();
            renderOverview();
            // This server opens on its own until it has a Server URL, since a join code needs one.
            if (!(config.OwnUrls || []).length) ui.thisServer.setValue(true);
            saveBars.clean();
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
        var built = buildEditor(server, conns);
        var key = server.Key;
        var handle = zooidModule.openEditorSidecar({
            title: shared.serverDisplayName(server),
            subtitle: (overview.Connections || []).filter(function (r) { return r.ServerId === serverId; }).map(function (r) { return r.Fingerprint; })[0] || '',
            body: built.body,
            page: made.page,
            ready: built.ready,
            saveText: tr('Save'),
            deleteText: tr('ButtonCut'),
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
                    reloadOverview();
                    return true;
                }).catch(function (err) {
                    shared.setStatus(built.line, (err && err.message) || tr('ErrorConnectionSave'), true, { timeout: 0 });
                    return false;
                });
            },
            onDelete: function (close) { cut(server, close); },
            onClose: function () { if (editor === handle) editor = null; }
        });
        editor = handle;
    }

    // cut
    // Asks first, then cuts a connection. The server forgets its rows.
    function cut(server, close) {
        var name = shared.serverDisplayName(server);
        zooidModule.confirmDialog(tr('ConfirmCutDetail'), { title: format('TitleCut', name), confirmText: tr('ButtonCut'), destructive: true }).then(function (confirmed) {
            if (!confirmed) return;
            return apiRequest('Connections/' + encodeURIComponent(server.Identity.ServerId) + '/Cut', 'POST').then(function () {
                close();
                shared.setStatus('connectionsStatus', format('ToastCut', name), false);
                return load();
            }, function () {
                shared.setStatus('connectionsStatus', tr('ErrorCut'), true, { timeout: 10000 });
            });
        });
    }

    // block
    // Asks first, then blocks a connection's server, which cuts it.
    function block(server, handle) {
        var name = shared.serverDisplayName(server);
        zooidModule.confirmDialog(tr('ConfirmBlockDetail'), { title: format('TitleBlock', name), confirmText: tr('ButtonBlock'), destructive: true }).then(function (confirmed) {
            if (!confirmed) return;
            handle.close();
            return setBlocked(server.Identity.ServerId, true);
        });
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
    function buildEditor(server, conns) {
        var body = make('div', 'stolon-stack');
        var line = status();
        body.appendChild(line);

        // General
        var general = editorSection(body, tr('General'), 'tune', true);
        var name = zooidModule.createInputField({ label: tr('LabelName'), help: tr('HelpServerName'), value: server.Name || '', placeholder: server.ServerName || server.Url || '' });
        var enabled = zooidModule.createCheckboxField({ label: tr('OptionEnabled'), help: tr('HelpServerEnabled'), checked: server.IsEnabled !== false });
        general.content.appendChild(name.element);
        general.content.appendChild(enabled.element);
        general.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderDirection')));
        var direction = zooidModule.createChoiceGroup(null, {
            label: tr('HeaderDirection'),
            choices: [
                { value: 'Pull', name: tr('ModePull'), text: tr('HelpModePull') },
                { value: 'Push', name: tr('ModePush'), text: tr('HelpModePush') },
                { value: 'Sync', name: tr('TabSync'), text: tr('HelpModeSync') }
            ],
            value: enumName(server.Mode, DIRECTIONS, 'Pull'),
            onChange: reflectDirection
        });
        general.content.appendChild(direction.element);
        general.content.appendChild(make('h3', 'stolon-subsection-title', null, tr('HeaderSyncTypes')));
        general.content.appendChild(help(tr('HelpSyncTypes')));
        var types = make('div', 'stolon-check-grid');
        var syncContent = zooidModule.createCheckboxField({ label: tr('SyncTypeContent'), checked: server.SyncContent !== false });
        var syncMetadata = zooidModule.createCheckboxField({ label: tr('LabelMetadata'), checked: server.SyncMetadata !== false });
        var syncPeople = zooidModule.createCheckboxField({ label: tr('People'), checked: server.SyncPeople !== false });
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
            value: enumName(server.ReaderRating, READER_RATINGS, 'Medium')
        });
        general.content.appendChild(rating.element);
        var playsAs = zooidModule.createUserSelector({ value: server.PlaysAsUserId || '', includeEmptyOption: true, emptyLabel: tr('Default'), fetchUsers: fetchUsers });
        general.content.appendChild(labeled(tr('LabelPlaysAs'), playsAs.element, tr('HelpPlaysAsConnection')));

        // Offered libraries
        var offeredSection = editorSection(body, tr('HeaderOfferedLibraries'), 'share', false);
        offeredSection.content.appendChild(help(tr('HelpOfferedLibraries')));
        var offered = zooidModule.createCheckboxList({
            items: localLibraries,
            idKey: 'Id',
            matchKey: idKey,
            value: server.OfferedLibraryIds || [],
            searchKeys: ['Name'],
            placeholder: tr('PlaceholderSearchLibraries'),
            emptyMessage: tr('EmptyLibraries'),
            renderRow: function (lib) { return { label: lib.Name, sublabel: (lib.Locations || []).join(', ') }; }
        });
        offeredSection.content.appendChild(offered.element);

        // Linking, for Push and Sync, since a Pull connection never links here. A holder also serves its pool cache
        // to every connection, under the same limits.
        var holder = isHolder(config);
        var linking = editorSection(body, tr('HeaderLinking'), 'link', false);
        var allowLinking = zooidModule.createCheckboxField({ label: tr('LabelAllowLinking'), help: tr('HelpAllowLinking'), checked: server.AllowLinking === true });
        linking.content.appendChild(allowLinking.element);
        var limits = make('div', 'stolon-indent stolon-stack');
        if (holder) limits.appendChild(help(tr('HelpLimitsCoverPool')));
        var maxStreams = zooidModule.createInputField({ label: tr('LabelLinkStreamsAtOnce'), help: tr('HelpLinkMaxStreams'), type: 'number', min: 0, max: 1000, value: String(server.LinkMaxStreams || 0) });
        var perViewer = zooidModule.createInputField({ label: tr('LabelLinkStreamsPerViewer'), help: tr('HelpLinkStreamsPerViewer'), type: 'number', min: 0, max: 1000, value: String(server.LinkMaxStreamsPerViewer || 0) });
        var honor = zooidModule.createCheckboxField({ label: tr('LabelHonorBitrateLimit'), help: tr('HelpHonorBitrateLimit'), checked: server.LinkHonorBitrateLimit === true });
        var speed = zooidModule.createInputField({ label: tr('LabelLinkSpeed'), help: tr('HelpLinkSpeed'), type: 'number', min: 0, max: 100000, value: String(server.LinkStreamSpeedMbps || 0) });
        var scheduled = zooidModule.createInputField({ label: tr('LabelScheduledLinkSpeed'), help: tr('HelpScheduledLinkSpeed'), type: 'number', min: 0, max: 100000, value: String(server.LinkScheduledStreamSpeedMbps || 0) });
        [maxStreams, perViewer, honor, speed, scheduled].forEach(function (f) { limits.appendChild(f.element); });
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
        var lock = zooidModule.createStringList({ values: server.AddressLock || [], placeholder: '203.0.113.0/24', inputLabel: tr('LabelAddressLock'), emptyText: tr('EmptyAddressLock') });
        addresses.content.appendChild(labeled(tr('LabelAddressLock'), lock.element, tr('HelpAddressLock')));

        // Library mappings, drawn once the libraries that connection offers arrive.
        var mappingsSection = editorSection(body, tr('HeaderLibraryMappings'), 'video_library', false);
        mappingsSection.content.appendChild(help(tr('HelpLibraryMappings')));
        var mappingsNote = help(tr('StatusLoadingLibraries'));
        mappingsSection.content.appendChild(mappingsNote);
        var mappings = null;
        var theirs = [];
        var ready = apiRequest('GetSourceLibraries', 'POST', shared.requestFor(server)).then(function (libraries) {
            theirs = (libraries || []).map(function (l) { return { Id: l.Id, Name: l.Name, Locations: l.Locations || [] }; });
            mappingsNote.remove();
            mappings = zooidModule.createRepeater({
                layout: 'card',
                titleText: '{SourceLibraryId}',
                addText: tr('ButtonAddLibraryMapping'),
                emptyText: tr('EmptyLibraryMappings'),
                value: mappingRows(server.LibraryMappings),
                newItem: function () { return { IsEnabled: true, SplitRootPaths: [], SplitRule: 'Balanced', VersionRule: 'HighestQuality', VersionsPerTitle: '0', FilterMode: 'AllowAll', FilteredItems: [] }; },
                fields: [
                    { key: 'SourceLibraryId', label: tr('LabelTheirLibrary'), type: 'select', required: true, options: theirs.map(function (l) { return { value: l.Id, label: l.Name }; }) },
                    { key: 'LocalLibraryId', label: tr('LabelLocalLibrary'), type: 'select', required: true, options: localLibraries.map(function (l) { return { value: l.Id, label: l.Name }; }) },
                    { key: 'LocalRootPath', label: tr('LabelLocalRootPath'), type: 'text', placeholder: tr('Default') },
                    { key: 'SplitRootPaths', label: tr('LabelSplitPaths'), type: 'tags' },
                    { key: 'SplitRule', label: tr('LabelSplitRule'), type: 'select', options: choices(SPLIT_RULES, ['SplitRuleBalanced', 'SplitRuleFillInOrder']), visible: function (item) { return (item.SplitRootPaths || []).length > 0; } },
                    { key: 'VersionRule', label: tr('LabelVersionRule'), type: 'select', options: choices(VERSION_RULES, ['VersionRuleHighestQuality', 'VersionRuleSmallest', 'OptionNewest', 'OptionRanked', 'VersionRuleKeepWhatIHave']) },
                    { key: 'VersionsPerTitle', label: tr('LabelVersionsPerTitle'), type: 'select', options: [{ value: '0', label: tr('VersionsAsTheyCame') }].concat([1, 2, 3, 4, 5].map(function (n) { return { value: String(n), label: String(n) }; })) },
                    { key: 'IsEnabled', label: tr('OptionEnabled'), type: 'toggle' }
                ]
            });
            mappingsSection.content.appendChild(mappings.element);
        }, function () {
            mappingsNote.textContent = tr('ErrorLoadTheirLibraries');
        });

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
        introduce.element.classList.toggle('stolon-hidden', others.length === 0);

        // reflectDirection
        // Shows Linking for Push and Sync only.
        function reflectDirection() {
            var pull = (direction.get() || 'Pull') === 'Pull';
            linking.element.classList.toggle('stolon-hidden', pull && !holder);
            allowLinking.element.classList.toggle('stolon-hidden', pull);
            reflectLinking();
        }

        // reflectLinking
        // Shows the limits while linking is allowed, and always on a holder.
        function reflectLinking() {
            var pull = (direction.get() || 'Pull') === 'Pull';
            limits.classList.toggle('stolon-hidden', !holder && (pull || !allowLinking.getValue()));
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
            ready: Promise.all([ready, playsAs.ready, offered.ready]),
            rank: function () { return parseInt(rank.getValue(), 10) || 1; },
            valid: function () { return alternatives.isValid() && (!mappings || mappings.isValid()); },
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
                    OfferedLibraryIds: offered.getValue(),
                    AllowLinking: allowLinking.getValue(),
                    LinkMaxStreams: count(maxStreams),
                    LinkMaxStreamsPerViewer: count(perViewer),
                    LinkHonorBitrateLimit: honor.getValue(),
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
                if (mappings) values.LibraryMappings = mappingsToSave(mappings.getValue(), theirs, localLibraries);
                return values;
            }
        };
    }

    // bindPage
    // Builds the sections. Stolon calls it once, the first time the page shows.
    function bindPage() {
        buildThisServer();
        buildCodes();
        buildUseCode();
        buildWaiting();
        buildConnections();
        buildBlocked();
    }
}
