// Adds "Change source" to the menus of Jellyfin's web client, for titles that stream through Jellyferry,
// and a button that opens the browse page for users who may add titles but cannot open the dashboard.
(function () {
    'use strict';

    // Old TV browsers have no dialogs. They keep the menus as they are.
    if (window.jellyferryMenu || !window.HTMLDialogElement || !window.MutationObserver) { return; }
    window.jellyferryMenu = true;

    var pressed = null;
    var socket = null;
    var access = null;
    var isPlacing = false;

    // Jellyfin sends "play this" to a device, and two tabs are one device. So this tab keeps its own socket at hand.
    window.WebSocket = class extends window.WebSocket {
        constructor(address, protocols) {
            super(address, protocols === undefined ? [] : protocols);
            if (/\/socket\b/.test(String(address))) { socket = this; }
        }
    };
    var waitLimit = 15 * 60 * 1000;

    function remember(e) {
        if (e.target instanceof Element && !e.target.closest('.actionSheet, .jf-source')) { pressed = e.target; }
    }

    ['click', 'contextmenu', 'touchstart', 'keydown'].forEach(function (name) {
        document.addEventListener(name, remember, { capture: true, passive: true });
    });

    // Names come from other servers, so they are only ever set as text.
    function element(tag, className, text) {
        var e = document.createElement(tag);
        if (className) { e.className = className; }
        if (text) { e.textContent = text; }
        return e;
    }

    function button(text, onClick) {
        var b = element('button', 'raised emby-button');
        b.type = 'button';
        b.appendChild(element('span', '', text));
        b.addEventListener('click', onClick);
        return b;
    }

    function call(path, query, type) {
        var client = window.ApiClient;
        return fetch(client.getUrl(path, query), {
            method: type || 'GET',
            headers: { Authorization: 'MediaBrowser Token="' + client.accessToken() + '"' }
        }).then(function (response) {
            return response.text().then(function (text) {
                var body = {};
                try { body = JSON.parse(text); } catch (e) { /* Not every answer has a body. */ }
                if (!response.ok) { throw new Error(body.detail || body.Detail || 'Something went wrong (HTTP ' + response.status + '). Try again.'); }
                return body;
            });
        }, function () { throw new Error('The Jellyfin server could not be reached.'); });
    }

    // Asks once per login what the user may do.
    function getAccess() {
        var client = window.ApiClient;
        var token = client && client.accessToken && client.accessToken();
        if (!token) { access = null; return Promise.resolve({}); }
        if (!access || access.token !== token) {
            var asked = access = { token: token, answer: {} };
            asked.promise = call('Jellyferry/Access').then(function (answer) { asked.answer = answer; return answer; }, function () {
                // Ask again later, but not at every change of the page.
                setTimeout(function () { if (access === asked) { access = null; } }, 30000);
                return {};
            });
            asked.promise.then(placeSoon);
        }
        return access.promise;
    }

    function getSession() {
        var id = window.ApiClient.deviceId();
        return call('Sessions', { deviceId: id }).then(function (sessions) {
            return sessions.filter(function (s) { return s.DeviceId === id; })[0];
        });
    }

    // Finds what an open menu is about.
    function findItem(from) {
        if (from.closest('.btnVideoOsdSettings')) {
            return getSession().then(function (session) {
                return session && session.NowPlayingItem ? { id: session.NowPlayingItem.Id, isPlaying: true, version: session.PlayState && session.PlayState.MediaSourceId } : null;
            });
        }

        var card = from.closest('[data-id][data-type]');
        var page = /[?&]id=([0-9a-f-]{32,36})/i.exec(window.location.hash);
        var id = card ? card.getAttribute('data-id') : from.closest('.btnMoreCommands') && page ? page[1] : null;
        return Promise.resolve(id ? { id: id, isPlaying: false } : null);
    }

    function extend(sheet) {
        var from = pressed;
        var isItemMenu = sheet.querySelector('[data-id="refresh"], [data-id="edit"], [data-id="copy-stream"]');
        var isPlayerMenu = from && from.closest('.btnVideoOsdSettings') && sheet.querySelector('[data-id="aspectratio"], [data-id="playbackrate"], [data-id="quality"], [data-id="stats"]');
        if (!from || !window.ApiClient || !(isItemMenu || isPlayerMenu)) { return; }
        getAccess().then(function (found) { return found.CanChangeSource ? findItem(from) : null; }).then(function (item) {
            return item && call('Jellyferry/Sources/' + item.id).then(function (info) { addEntry(sheet, item, info); });
        }).catch(function () { /* Not a streamed title, or not an administrator. */ });
    }

    function addEntry(sheet, item, info) {
        var model = sheet.querySelector('.actionSheetMenuItem');
        if (!model || !document.body.contains(sheet) || sheet.querySelector('[data-id="jellyferry-source"]')) { return; }
        var entry = model.cloneNode(true);
        entry.setAttribute('data-id', 'jellyferry-source');
        entry.removeAttribute('autofocus');
        entry.querySelector('.actionSheetItemText').textContent = 'Change source';
        var aside = entry.querySelector('.listItemAside');
        if (aside) { aside.remove(); }
        var icon = entry.querySelector('.actionsheetMenuItemIcon');
        if (icon) {
            icon.className = 'actionsheetMenuItemIcon listItemIcon listItemIcon-transparent material-icons swap_horiz';
            icon.removeAttribute('style');
        }

        // The menu closes itself after a click on any of its entries.
        entry.addEventListener('click', function () { setTimeout(function () { open(item, info); }, 300); });
        var next = sheet.querySelector('[data-id="edit"], [data-id="refresh"], [data-id="stats"]') || model;
        next.parentNode.insertBefore(entry, next);

        // The menu may still be growing into place, so its box is no use here.
        var top = parseFloat(sheet.style.top);
        if (top + sheet.offsetHeight > window.innerHeight) { sheet.style.top = Math.max(0, window.innerHeight - sheet.offsetHeight) + 'px'; }
    }

    function describe(release) {
        return [
            release.Quality,
            release.Size ? (release.Size / 1073741824).toFixed(release.Size < 10737418240 ? 1 : 0) + ' GB' : '',
            release.Seeders === null || release.Seeders === undefined ? '' : release.Seeders + (release.Seeders === 1 ? ' seeder' : ' seeders'),
            release.Source
        ].filter(Boolean).join(' · ');
    }

    // Plays a version on this device, from where it is now.
    function play(item, version) {
        return getSession().then(function (session) {
            if (!session) { throw new Error('Jellyfin does not know this device yet. Reload the page and try again.'); }
            var query = { playCommand: 'PlayNow', itemIds: item.id, mediaSourceId: version.Id };
            var playing = session.NowPlayingItem;
            if (item.isPlaying && !(playing && playing.Id === item.id)) { throw new Error('This title is not playing any more.'); }
            if (item.isPlaying) { query.startPositionTicks = (session.PlayState && session.PlayState.PositionTicks) || 0; }
            if (!socket || socket.readyState !== WebSocket.OPEN) { return call('Sessions/' + session.Id + '/Playing', query, 'POST'); }
            socket.dispatchEvent(new MessageEvent('message', {
                data: JSON.stringify({
                    MessageType: 'Play',
                    MessageId: Date.now().toString(16).padStart(32, '0'),
                    Data: { PlayCommand: 'PlayNow', ItemIds: [item.id], MediaSourceId: version.Id, StartPositionTicks: query.startPositionTicks }
                })
            }));
        });
    }

    function open(item, info) {
        var dialog = element('dialog', 'jf-source');
        var style = element('style', '', '.jf-source{box-sizing:border-box;width:min(46em,94vw);max-height:86vh;overflow:auto;padding:1.25em 1.5em;border:0;border-radius:.5em;background:#202020;color:#eee;font:inherit}'
            + '.jf-source::backdrop{background:rgba(0,0,0,.6)}.jf-source h2{margin:0 0 .25em}.jf-source h3{margin:1.25em 0 .25em}'
            + '.jf-source .jf-row{display:flex;gap:1em;align-items:center;padding:.7em 0;border-top:1px solid rgba(128,128,128,.35)}'
            + '.jf-source .jf-row>div{flex:1 1 auto;min-width:0;overflow-wrap:anywhere}.jf-source .jf-row button{flex:none}.jf-source button:disabled{opacity:.45}.jf-source .jf-dim{opacity:.75;font-size:.9em}'
            + '.jf-source .jf-foot{margin-top:1.25em;text-align:end}');
        var message = element('p', '');
        message.setAttribute('role', 'status');
        var versions = element('div');
        var releases = element('div');
        var note = element('p', 'jf-dim', 'Searching your sources…');
        var foot = element('div', 'jf-foot');
        foot.appendChild(button('Close', function () { dialog.close(); }));
        var heading = element('h2', '', 'Change source');
        heading.id = 'jf-source-heading';
        dialog.setAttribute('aria-labelledby', heading.id);
        dialog.append(style, heading, element('div', 'jf-dim', info.Name), message, versions, element('h3', '', 'Other releases'), note, releases, foot);

        // Otherwise the player reacts to the same keys.
        dialog.addEventListener('keydown', function (e) { e.stopPropagation(); });
        dialog.addEventListener('close', function () { dialog.remove(); });

        function start(version, control) {
            control.disabled = true;
            play(item, version).then(function () { dialog.close(); }).catch(function (error) {
                control.disabled = false;
                message.textContent = error.message;
            });
        }

        function showVersions() {
            var rows = info.Versions.map(function (version, index) {
                var row = element('div', 'jf-row');
                var text = element('div');
                text.append(element('div', '', version.Name));
                var isCurrent = item.isPlaying && version.Id === item.version;
                var facts = [isCurrent ? 'Playing now' : '', index === 0 && info.Versions.length > 1 ? 'Plays first on this device' : ''].filter(Boolean);
                if (facts.length) { text.append(element('div', 'jf-dim', facts.join(' · '))); }
                var control = button(item.isPlaying ? 'Switch' : 'Play', function () { start(version, control); });
                control.disabled = isCurrent;
                row.append(text, control);
                return row;
            });
            versions.replaceChildren.apply(versions, rows.length ? [element('h3', '', 'In your library')].concat(rows) : []);
        }

        // The debrid service has to fetch it, and Jellyfin has to find it, before it can play.
        function waitFor(torrentId, status, since) {
            if (!dialog.open) { return; }
            var again = function () { setTimeout(function () { waitFor(torrentId, status, since); }, 3000); };
            Promise.all([call('Jellyferry/Browse/Added'), call('Jellyferry/Sources/' + item.id)]).then(function (answers) {
                var added = answers[0].filter(function (a) { return a.TorrentId === torrentId; })[0];
                info = answers[1];
                var version = info.Versions.filter(function (v) { return v.TorrentId === (added && added.LibraryId || torrentId); })[0];
                if (added && (added.State === 'Failed' || added.State === 3)) {
                    status.textContent = added.Problem;
                } else if (version) {
                    showVersions();
                    status.textContent = 'Ready';
                    message.textContent = version.Name + ' is ready.';
                    if (item.isPlaying) { play(item, version).then(function () { dialog.close(); }).catch(function (error) { message.textContent = error.message; }); }
                } else if (added && (added.State === 'Ready' || added.State === 2)) {
                    status.textContent = info.Versions.length ? 'Fetched. Waiting for Jellyfin to add it…' : 'Fetched. The episodes appear in Jellyfin in a moment.';
                    if (info.Versions.length && Date.now() - since < waitLimit) { again(); }
                } else {
                    status.textContent = (added && added.Percent > 0 ? 'Your debrid service is fetching it: ' + Math.round(added.Percent) + '%.' : 'Waiting for your debrid service.') + ' You can close this. It goes on without you.';
                    if (Date.now() - since < waitLimit) { again(); }
                }
            }).catch(function (error) { status.textContent = error.message; });
        }

        function showReleases(result) {
            var problems = result.Problems.join(' ');
            note.textContent = result.Releases.length ? 'The one you choose plays first from now on, among those of the same resolution. ' + problems : problems || 'No releases found.';
            result.Releases.forEach(function (release) {
                var row = element('div', 'jf-row');
                var text = element('div');
                var status = element('div', 'jf-dim', describe(release) + (info.Added.indexOf(release.Name) >= 0 ? ' · added before' : ''));
                text.append(element('div', '', release.Name), status);
                var control = button('Use', function () {
                    control.disabled = true;
                    status.textContent = 'Adding…';
                    call('Jellyferry/Sources/' + item.id + '/Releases/' + release.Id, null, 'POST').then(function (added) {
                        waitFor(added.TorrentId, status, Date.now());
                    }).catch(function (error) {
                        control.disabled = false;
                        status.textContent = error.message;
                    });
                });
                row.append(text, control);
                releases.appendChild(row);
            });
        }

        document.body.appendChild(dialog);
        showVersions();
        dialog.showModal();
        call('Jellyferry/Sources/' + item.id + '/Releases').then(showReleases).catch(function (error) { note.textContent = error.message; });
    }

    // The old and the new layout each have a header with a search button, and the client can build them again at any time.
    function place() {
        isPlacing = false;
        getAccess();
        var isWanted = !!access && access.answer.CanBrowse && !access.answer.IsAdministrator;
        document.querySelectorAll('.jf-browse-button').forEach(function (b) {
            if (!isWanted || !b.nextElementSibling || !b.nextElementSibling.matches('.headerSearchButton, a[href$="#/search"]')) { b.remove(); }
        });
        if (!isWanted) { return; }
        document.querySelectorAll('.headerSearchButton, header a[href$="#/search"]').forEach(function (search) {
            if (search.previousElementSibling && search.previousElementSibling.classList.contains('jf-browse-button')) { return; }
            var b = element('button', search.className + ' jf-browse-button');
            b.classList.remove('headerSearchButton', 'hide');
            b.type = 'button';
            b.title = 'Add titles';
            b.setAttribute('aria-label', 'Add titles');
            var icon = element('span', 'material-icons library_add');
            icon.setAttribute('aria-hidden', 'true');
            b.appendChild(icon);
            b.addEventListener('click', openBrowser);
            search.parentNode.insertBefore(b, search);
        });
    }

    function placeSoon() {
        if (!isPlacing) { isPlacing = true; setTimeout(place, 100); }
    }

    // Opens the page of the dashboard in a dialog, in the same way as the client opens it there.
    function openBrowser() {
        if (document.querySelector('.jf-browser')) { return; }
        fetch(window.ApiClient.getUrl('Jellyferry/Web/browse.html')).then(function (response) {
            if (!response.ok) { throw new Error(); }
            return response.text();
        }).then(showBrowser).catch(function () { window.alert('The page could not be opened. Try again.'); });
    }

    function showBrowser(text) {
        var page = document.importNode(new DOMParser().parseFromString(text, 'text/html').querySelector('[data-role="page"]'), true);
        var scripts = Array.prototype.slice.call(page.querySelectorAll('script'));
        scripts.forEach(function (s) { s.remove(); });
        page.className = '';
        page.querySelector('h1').textContent = 'Add titles';
        page.querySelector('h1').id = 'jf-browser-heading';

        var dialog = element('dialog', 'jf-browser');
        dialog.setAttribute('aria-labelledby', 'jf-browser-heading');
        var colors = [document.body, document.documentElement].map(function (e) { return window.getComputedStyle(e); });
        var back = colors.map(function (c) { return c.backgroundColor; }).filter(function (c) { return !/^(transparent|rgba\(.*, 0\))$/.test(c); })[0];
        var style = element('style', '', '.jf-browser{box-sizing:border-box;width:100vw;height:100vh;height:100dvh;max-width:none;max-height:none;margin:0;border:0;overflow:auto;'
            + 'padding:max(1em,env(safe-area-inset-top)) max(4vw,env(safe-area-inset-right)) max(2em,env(safe-area-inset-bottom)) max(4vw,env(safe-area-inset-left));font:inherit}'
            + '.jf-browser-close{position:sticky;top:0;z-index:1;float:right}');
        dialog.style.background = back || '#101010';
        dialog.style.color = colors[0].color;
        var close = button('Close', function () { dialog.close(); });
        close.classList.add('jf-browser-close');
        dialog.append(style, close, page);

        // The back button closes the page, and nothing else.
        var onBack = function () { isBack = true; dialog.close(); };
        var isBack = false;
        window.history.pushState(window.history.state, '');
        window.addEventListener('popstate', onBack);
        dialog.addEventListener('keydown', function (e) { e.stopPropagation(); });
        dialog.addEventListener('close', function () {
            window.removeEventListener('popstate', onBack);
            page.dispatchEvent(new Event('pagehide'));
            dialog.remove();
            if (!isBack) { window.history.back(); }
        });

        document.body.appendChild(dialog);
        scripts.forEach(function (s) { page.appendChild(element('script', '', s.textContent)); });
        dialog.showModal();
        page.dispatchEvent(new Event('pageshow'));
    }

    new MutationObserver(placeSoon).observe(document.body, { childList: true, subtree: true });
    placeSoon();

    new MutationObserver(function (changes) {
        changes.forEach(function (change) {
            change.addedNodes.forEach(function (node) {
                if (!(node instanceof Element)) { return; }
                var sheet = node.matches('.actionSheet') ? node : node.querySelector('.actionSheet');
                if (sheet) { extend(sheet); }
            });
        });
    }).observe(document.body, { childList: true });
})();
