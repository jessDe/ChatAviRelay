// ChatAvi VRCX bridge v1
;(() => {
    const keyText = "__CHATAVI_KEY__";
    const prefix = '{"Type":"ChatAvi.Lobby.v1","Nonce":"';
    const reserved = new Set(["directory", "downloads", "jobs", "login", "p", "popout",
        "search", "settings", "signup", "store", "subscriptions", "turbo", "videos", "wallet"]);

    // Keep Twitch's original bare login on the wire. Other platforms use
    // the same provider:address keys as the relay's normal channel picker.
    function channel(link) {
        if (typeof link !== "string" || link.length > 2048) return;
        const match = /^(?:https?:\/\/)?(?:(?:www|m)\.)?([\w.]+)\/([^?#\s]+?)(?:\/)?(?:[?#].*)?$/i.exec(link.trim());
        if (!match) return;
        const host = match[1].toLowerCase(), path = match[2], lower = path.toLowerCase();
        if (host === "twitch.tv" && /^[a-z0-9_]{1,25}$/.test(lower) && !reserved.has(lower)) return lower;
        if (host === "kick.com") {
            const login = /^(?:popout\/([\w-]{1,40})\/chat|([\w-]{1,40}))$/.exec(lower);
            const name = login?.[1] || login?.[2];
            if (name && !/^(?:browse|categories|dashboard|settings|search|login|signup|following|clips|videos|popout)$/.test(name))
                return "Kick:" + name;
        }
        if (host === "youtube.com" || host === "youtu.be") {
            let video = path;
            if (host === "youtube.com") {
                let handle;
                try { handle = decodeURIComponent(lower).replace(/\/live$/, ""); } catch { return; }
                if (/^@[\p{L}\p{M}\p{N}_.-]{1,60}$/u.test(handle)) return "YouTube:" + handle.toLowerCase();
                if (/^channel\/UC[\w-]{22}(?:\/live)?$/.test(path)) return "YouTube:" + path.slice(0, 32);
                video = path === "watch" || path === "live_chat"
                    ? /[?&]v=([\w-]{11})(?:[&#]|$)/.exec(link.split("#")[0])?.[1]
                    : /^live\/([\w-]{11})$/.exec(path)?.[1];
            }
            if (video && /^[\w-]{11}$/.test(video)) return "YouTube:" + video;
        }
        if (host === "tiktok.com" && /^@\w[\w.]{0,23}(?:\/live)?$/.test(lower)) {
            const name = lower.split("/")[0];
            if (!name.endsWith(".")) return "TikTok:" + name;
        }
        if (host === "fansly.com") {
            const name = lower.replace(/^live\//, "");
            if (/^\w[\w.-]{0,63}$/.test(name) && !/^(live|broadcast|chatroom|messages|creator|settings|home|login|post|explore|notifications|subscriptions)$/.test(name))
                return "Fansly:" + name;
        }
    }

    // Send only recognized profile addresses, without tracking parameters or fragments.
    function profilePage(link) {
        if (typeof link !== "string") return;
        const address = link.trim().replace(/^https?:\/\//i, "").split(/[?#]/, 1)[0].replace(/\/$/, "");
        const page = /^(?:www\.)?(linktr\.ee|beacons\.ai|bio\.link|solo\.to|allmylinks\.com)\/([a-z0-9_][a-z0-9_.-]{0,63})$/i.exec(address);
        if (page) return page[1].toLowerCase() + "/" + page[2];
        if (/^[a-z0-9][a-z0-9-]{0,61}[a-z0-9]\.carrd\.co$/i.test(address)) return address.toLowerCase();
    }

    function noteChannels(text) {
        if (typeof text !== "string") return [];
        // VRChat can substitute punctuation in saved notes. Only retain the channel,
        // never the surrounding text, tracking arguments or any other URLs.
        const normalized = text.normalize("NFKC").replace(/\u2044/g, "/").replace(/\u02f8/g, ":");
        const links = /(?:^|[\s([{<"'|,;])((?:https?:\/\/)?(?:(?:www|m)\.)?(?:twitch\.tv|kick\.com|youtube\.com|youtu\.be|tiktok\.com|fansly\.com)\/[^\s)\]}>"'|,;]+)/gi;
        return Array.from(normalized.matchAll(links), match => channel(match[1].replace(/[.!,:;]$/, ""))).filter(Boolean);
    }

    // The same 16 px marks as PlatformIcons.Pixels, encoded as PNGs so VRCX
    // can draw them offline without requesting anything from a streaming site.
    const icons = {
        Twitch: "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAAB2SURBVDhPvY+BDYAgDATZiZ3ciZ26E+Yb0KdQBTV+8gmQ3gEhUFLMeaXMHrCkfBsRI2DrtwIMbue2rqcFOsiCSOe/CPCFRljW8wInmHksqLe7AvwZQyhD2nJzA3cCqsIEDeErAV5jzyyrsUNeLTfMMjDKK3g1OxfwOH4WSuPgAAAAAElFTkSuQmCC",
        YouTube: "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAABUSURBVDhPY2AYVOA/g/F/YjC6PqI1omOKNMMNQRcgFeM2YObM///PnPn/3zgNU45oA2AAxEaXJ8kAPC7BbwAejYQNIKCRsAFEYorTAtmpEa5xwAEAJveaQRYuTqIAAAAASUVORK5CYII=",
        Kick: "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAABgSURBVDhPY2CAgP9kYoo0ww0BM4zTGP6n/Udg4zMIRcYz0eTSSDAApBnEJssAdDGSDMCHKTIASSNpBsC8NHAGwDDFBoAwUYFIcTTCExJaIiLZALAcMUmZAgwG6ILEYgYAvLCXd0VuDXUAAAAASUVORK5CYII=",
        TikTok: "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAADCSURBVDhPnZPhDcUgCITZyZ3YiZ3ciZejqIjoj3cJbWO5D4VI9EnLYNbWu8Xx74uH2QGirgckL9QAVZXWzpxi4QqwXTAr7aDCeAO4ZD9OMoGOKg8A1JvnRCO6DYOFbzc2UZlVRex7BwRzFJIigKlpI7I3YgGqrXqVDDiOjAeqb2I2838AkTXv1IMrAIlTaB4A3pcpkQeAyLoeIWMaU7gXp3kBUNFGVUkkji3HvmBzHgLQzZfqBjggOCsaCeOYfc4Z5h869xRvbHCgJwAAAABJRU5ErkJggg==",
        Fansly: "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAYAAAAf8/9hAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAABXSURBVDhP1Y5BCgAgCAT7U6/ttQXBQo4iRZca8NCuI5XyHLX1zkxk3Sw5O51b4Dvr3IHlpsnZucwFwS+ibs1MSDnqjCwoUEplwWUO90MoHcniShZX8j8Myh7Zjaf/+i8AAAAASUVORK5CYII="
    };
    const platformOf = key => key.includes(":") ? key.split(":")[0] : "Twitch";
    const styles = new Set();
    let badgeStyle;

    // One rule per observed combination. Only built-in names enter the CSS.
    // Avoid inserting children into Vue's recycled display-name elements.
    function badgeKey(live) {
        const names = Object.keys(icons).filter(name => live.has(name));
        const key = names.join(" ");
        if (!key || styles.has(key) || !badgeStyle) return key;
        const backgrounds = names.map((name, i) =>
            'url("data:image/png;base64,' + icons[name] + '") right ' +
            ((names.length - 1 - i) * 18) + 'px center / 16px 16px no-repeat');
        badgeStyle.sheet.insertRule('[' + marker + '="' + key + '"]::before {' +
            'padding-right:' + (names.length * 18 + 2) + 'px; background:' + backgrounds.join(",") + '; }');
        styles.add(key);
        return key;
    }

    // Keep VRChat IDs inside VRCX. Relay returns indices into one scan's ordered lists.
    const pending = new Map();
    let active = null, refresh = null, observer = null, viewport = null;
    const marker = "data-chatavi-live";

    // FriendsSidebar virtualizes its rows. Match the complete label each time,
    // including the optional nickname or star, and skip ambiguous names.
    const nameSelector = "[data-index] .isolate.cursor-pointer > .flex-1.overflow-hidden.h-9 > span.block.truncate.font-medium";
    function sidebarRows() {
        const rows = new Map();
        if (typeof document === "undefined") return rows;
        const names = new Map();
        for (const [id, friend] of window.$pinia.friend?.friends ?? []) {
            const name = friend.ref?.displayName ?? friend.name;
            if (!name) continue;
            const variants = [name, name + " ⭐"];
            if (friend.$nickName) variants.push(name + " (" + friend.$nickName + ")");
            for (const text of variants) names.set(text, names.has(text) ? null : id);
        }
        for (const span of document.querySelectorAll(nameSelector)) {
            const id = names.get(span.textContent.trimEnd());
            if (id) rows.set(span, id);
        }
        return rows;
    }

    function render() {
        if (active && (window.$pinia.user?.currentUser?.id !== active.owner || Date.now() >= active.expires))
            active = null;
        const targets = new Map();
        let container = null;
        if (active) for (const [span, id] of sidebarRows()) {
            container ??= span.closest("[data-index]").parentElement;
            if (active.badges.has(id)) targets.set(span, active.badges.get(id));
        }
        // Clear recycled labels before the next paint. The timer also handles
        // expiry and reattaching when the Friends tab is reopened.
        if (container !== viewport) {
            observer?.disconnect();
            viewport = container;
            if (viewport) {
                observer ??= new MutationObserver(render);
                observer.observe(viewport, { childList: true, characterData: true, subtree: true });
            }
        }
        for (const el of document.querySelectorAll("[data-chatavi-live]"))
            if (!targets.has(el)) el.removeAttribute(marker);
        for (const [el, key] of targets)
            if (el.getAttribute(marker) !== key) el.setAttribute(marker, key);
        if (!active && refresh !== null) {
            clearInterval(refresh);
            refresh = null;
        }
    }

    function applyLive(packet) {
        if (active && packet.Token === active.token && packet.Channels?.length === 0 && packet.Pages?.length === 0) {
            active = null;
            render();
            return;
        }
        const scan = pending.get(packet.Token);
        if (!scan || Date.now() >= scan.expires || scan.owner !== window.$pinia.user?.currentUser?.id) return;
        pending.delete(packet.Token);
        const live = new Map();
        function mark(ids, names) {
            for (const id of ids) {
                if (!live.has(id)) live.set(id, new Set());
                for (const name of names) live.get(id).add(name);
            }
        }
        if (!Array.isArray(packet.Channels) || !Array.isArray(packet.Pages)) return;
        for (const index of packet.Channels) {
            if (!Number.isInteger(index) || !scan.channels[index]) return;
            mark(scan.channels[index], [scan.platforms[index]]);
        }
        // Older relays only send page indices. Keep the text badge in that
        // case instead of guessing which of the page's streams is live.
        const platforms = packet.PagePlatforms;
        if (platforms != null && (!Array.isArray(platforms) || platforms.length !== packet.Pages.length)) return;
        for (const [i, index] of packet.Pages.entries()) {
            if (!Number.isInteger(index) || !scan.pages[index]) return;
            const names = platforms == null ? [] : platforms[i];
            if (!Array.isArray(names) || names.some(name => !scan.enabled.has(name))) return;
            mark(scan.pages[index], names);
        }
        const badges = new Map();
        for (const [id, names] of live) badges.set(id, badgeKey(names));
        active = badges.size ? { owner: scan.owner, badges, token: packet.Token, expires: Date.now() + 20000 } : null;
        if (active && refresh === null) refresh = setInterval(render, 750);
        render();
    }

    // VRCX keeps some friend profiles only in its local cache. Read that cache
    // in the background without making any additional VRChat API requests.
    let savedOwner, nextRefresh = 0, savedLinks = new Map();
    function refreshSavedLinks(owner) {
        if (owner !== savedOwner) {
            savedOwner = owner;
            savedLinks.clear();
            nextRefresh = 0;
        }
        if (Date.now() < nextRefresh || !window.database?.getAllUserProfiles) return;
        nextRefresh = Date.now() + 60000;
        window.database.getAllUserProfiles().then(profiles => {
            if (savedOwner !== owner) return;
            savedLinks = new Map(profiles.filter(p => Array.isArray(p.bioLinks) && p.bioLinks.length)
                .map(p => [p.userId, p.bioLinks]));
        }).catch(() => {});
    }

    function snapshot(checkNotes, sidebar, platforms) {
        const enabled = new Set(platforms.split(","));
        const include = key => key && enabled.has(platformOf(key));
        const { location, user, game, friend } = window.$pinia;
        const lobby = location?.lastLocation;
        if (!game || !lobby?.playerList || !user?.cachedProfiles) return { state: "unsupported" };
        const owner = user.currentUser?.id;
        if (!owner) return { state: "idle" };
        const inGame = game.isGameRunning && lobby.location;
        const channels = new Map();
        const pages = new Map();
        function add(source, key, id) {
            if (!source.has(key)) source.set(key, new Set());
            source.get(key).add(id);
        }
        const fromNotes = new Set();
        let players = 0, loaded = 0;
        function collect(id, destinations, addresses, isFriend) {
            const cached = user.cachedUsers?.get(id) ?? friend?.friends?.get(id)?.ref;
            let manual = [];
            if (checkNotes) {
                // A just-cleared note is an empty string. Do not revive the older synced copy.
                const note = cached?.note ?? user.state?.notes?.get(id);
                manual = noteChannels(note).concat(noteChannels(cached?.$memo)).filter(include);
                for (const name of manual) {
                    if (!isFriend) fromNotes.add(name);
                    add(destinations, name, id);
                }
            }
            const links = user.cachedProfiles.get(id)?.bioLinks ??
                (isFriend && !cached?.bioLinks?.length ? savedLinks.get(id) : cached?.bioLinks);
            if (!Array.isArray(links)) return;
            if (!isFriend) loaded++;
            const direct = links.map(channel).filter(include);
            if (direct.length) direct.forEach(name => add(destinations, name, id));
            else if (!manual.length) links.map(profilePage).filter(Boolean).slice(0, 3).forEach(page => add(addresses, page, id));
        }
        if (inGame) for (const id of lobby.playerList.keys()) {
            if (!id || id === owner) continue;
            players++;
            collect(id, channels, pages, false);
        }
        const result = { state: inGame ? "ready" : "idle", players, loaded, channels: [...channels.keys()].slice(0, 512),
            pages: [...pages.keys()].slice(0, 256), noteChannels: fromNotes.size };
        if (!sidebar) return result;
        refreshSavedLinks(owner);
        const friends = new Set(sidebarRows().values());
        for (const [id, entry] of friend?.friends ?? [])
            if (entry.state === "online" || entry.state === "active") friends.add(id);
        const friendChannels = new Map(), friendPages = new Map();
        for (const id of friends) if (id && id !== owner) collect(id, friendChannels, friendPages, true);
        const badgeToken = btoa(String.fromCharCode(...crypto.getRandomValues(new Uint8Array(16))));
        for (const [token, scan] of pending) if (Date.now() >= scan.expires) pending.delete(token);
        if (pending.size >= 8) pending.delete(pending.keys().next().value);
        const sidebarChannels = [...friendChannels.keys()].slice(0, 512);
        pending.set(badgeToken, { owner, enabled, platforms: sidebarChannels.map(platformOf),
            channels: [...friendChannels.values()].slice(0, 512), pages: [...friendPages.values()].slice(0, 256),
            expires: Date.now() + 20000 });
        return { ...result, badgeToken, sidebarChannels,
            sidebarPages: [...friendPages.keys()].slice(0, 256) };
    }

    // SendIpc broadcasts to every IPC client. Seal the response for this installation
    // and bind it to the request so another client can't replay an old lobby.
    async function reply(nonce, checkNotes, sidebar, platforms) {
        const raw = Uint8Array.from(atob(keyText), c => c.charCodeAt(0));
        const key = await crypto.subtle.importKey("raw", raw, "AES-GCM", false, ["encrypt"]);
        const iv = crypto.getRandomValues(new Uint8Array(12));
        const encode = text => new TextEncoder().encode(text);
        const data = await crypto.subtle.encrypt({ name: "AES-GCM", iv, additionalData: encode(nonce) },
            key, encode(JSON.stringify(snapshot(checkNotes, sidebar, platforms))));
        const bytes = new Uint8Array(data);
        let binary = String.fromCharCode(...iv);
        for (let offset = 0; offset < bytes.length; offset += 8192)
            binary += String.fromCharCode(...bytes.subarray(offset, offset + 8192));
        const payload = btoa(binary);
        await window.AppApi.SendIpc("ChatAvi.Lobby.v1", nonce + "." + payload);
    }

    function attach() {
        const store = window.$pinia?.vrcx;
        if (!store?.ipcEvent) return setTimeout(attach, 1000);
        const original = store.ipcEvent;
        if (typeof document !== "undefined") {
            badgeStyle = document.createElement("style");
            badgeStyle.textContent = '[data-chatavi-live]::before { content: "[LIVE]"; display: inline-block; ' +
                'color: #ff414b; font-weight: 750; margin-right: .3em; line-height: 18px; }';
            document.head.appendChild(badgeStyle);
        }
        store.ipcEvent = function (packet, ...args) {
            if (typeof packet === "string" && packet.startsWith('{"Type":"ChatAvi.Live.v1",')) {
                try { applyLive(JSON.parse(packet)); } catch { console.warn("ChatAvi could not refresh live labels."); }
                return;
            }
            if (typeof packet !== "string" || !packet.startsWith(prefix))
                return original.call(this, packet, ...args);
            const match = /^([A-F0-9]{32})"(,"Notes":true)?(,"Sidebar":true)?(?:,"Platforms":"([A-Za-z,]{1,80})")?\}$/.exec(packet.slice(prefix.length));
            if (match)
                return reply(match[1], Boolean(match[2]), Boolean(match[3]), match[4] ?? "Twitch").catch(() => console.warn("ChatAvi could not read the lobby."));
        };
    }
    attach();
})();
// End ChatAvi VRCX bridge
