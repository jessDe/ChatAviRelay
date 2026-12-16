(source, streamArt = true) => {
    // Drain small batches across the WebView boundary. Keep watching while
    // WinUI is painting or busy sending OSC, including virtualized lists.
    const key = "__chatAviReader1";
    if (window[key]) return window[key](streamArt);
    const artwork = source.artwork?.();
    const seen = new WeakMap(), pending = [], dirty = new Set();
    const session = crypto.randomUUID?.() || String(Date.now());
    let serial = 0, lastRow = 0;
    function parts(nodes) {
        const result = [];
        let budget = 1000;
        function append(text, image) {
            if (!text || budget <= 0 || result.length >= 100) return;
            text = text.slice(0, budget);
            budget -= text.length;
            if (!image && result.length && !result.at(-1).image) result.at(-1).text += text;
            else result.push({text, image});
        }
        function visit(node) {
            if (!node || budget <= 0) return;
            if (node.nodeType === 3) { append(node.data); return; }
            if (node.nodeType !== 1 || node.matches('script,style,svg,time,[hidden],[aria-hidden=true]:not(img)')) return;
            if (node.matches('img')) {
                const text = node.alt || node.title || node.getAttribute("aria-label") || "[emote]";
                const count = result.length;
                append(text, node.currentSrc || node.src);
                if (artwork && result.length > count) result.at(-1).media = node;
            } else if (node.matches("br")) append("\n");
            else for (const child of node.childNodes) visit(child);
        }
        for (const node of nodes) visit(node);
        return result;
    }
    function after(row, node) {
        const result = [];
        for (let cursor = node; cursor && cursor !== row; cursor = cursor.parentElement)
            for (let next = cursor.nextSibling; next; next = next.nextSibling) result.push(next);
        return result;
    }
    function collect(row) {
        const old = seen.get(row);
        const explicit = source.id(row);
        const deleted = source.deleted?.(row) || false;
        if (deleted) {
            if (old?.deleted || !(explicit || old?.id)) return;
            const id = explicit || old.id;
            seen.set(row,{id,deleted:true});
            pending.push({id,deleted:true});
            return;
        }
        const data = source.read(row,parts,after);
        if (!data?.name || !data.parts?.some(part => part.text.trim())) return;
        const name = data.name.textContent.trim().replace(/[:：]\s*$/,"").slice(0,80);
        if (!name) return;
        const signature = name+"\n"+data.parts.map(p=>p.text).join("");
        if (old && (explicit ? old.id === explicit : old.signature === signature)) return;
        const id = explicit || (session + "-" + (++serial));
        seen.set(row,{id,signature});
        const rgb = getComputedStyle(data.name).color.match(/\d+/g);
        const color = data.name.style.color && rgb?.length >= 3 ?
            "#" + rgb.slice(0,3).map(n=>Number(n).toString(16).padStart(2,"0")).join("") : null;
        pending.push({id,name,parts:data.parts,user:data.user,color,highlight:!!data.highlight,verified:data.verified});
        lastRow = Date.now();
    }
    function inspect(node) {
        if (node.nodeType === 3) node = node.parentElement;
        if (!node?.closest) return;
        const row = node.closest(source.rows);
        if (row) dirty.add(row);
        else for (const child of node.querySelectorAll(source.rows)) dirty.add(child);
    }
    function flush() {
        for (const row of dirty) {
            try { collect(row); } catch { /* Ignore a partially mounted row. */ }
        }
        dirty.clear();
        if (pending.length>128) pending.splice(0,pending.length-128);
    }
    // A single-page viewer can navigate without destroying this observer.
    const leftRoom = () => source.path != null && location.pathname !== source.path;
    const observer = new MutationObserver(records=>{
        if (leftRoom()) { dirty.clear(); pending.length = 0; return; }
        for (const change of records) {
            if (change.type === "childList") {
                for (const node of change.addedNodes) inspect(node);
            } else if (change.type === "characterData" || change.target.matches(source.rows)) inspect(change.target);
        }
        // Wait for badges and text to finish mounting before deciding whether a row is public.
        if (!source.defer) flush();
        else if (dirty.size > 256) {
            const recent = Array.from(dirty).slice(-128);
            dirty.clear();
            for (const row of recent) dirty.add(row);
        }
    });
    observer.observe(document.documentElement,{subtree:true,childList:true,characterData:true,attributes:true,
        attributeFilter:["is-deleted","deleted","data-deleted","data-message-id"]});
    for (const row of document.querySelectorAll(source.rows)) dirty.add(row);
    let first = true;
    window[key] = enabled => {
        if (leftRoom() || source.blocked?.()) {
            dirty.clear();
            pending.length = 0;
            artwork?.clear();
            return {state:"action", rows:[]};
        }
        if (first || source.defer) flush();
        if (first) pending.splice(0, Math.max(0,pending.length-6));
        first = false;
        const video = source.video?.();
        const ready = Date.now()-lastRow<15000 || document.querySelector(source.ready);
        const state = ready ? "ready" : source.notice?.() || (document.querySelector("iframe[src*='captcha'],[id*='captcha'],form[action*='consent']") ?
            "action" : source.ended && document.querySelector(source.ended) ? "ended" : "waiting");
        const rows = pending.splice(0,128);
        const media = artwork?.drain(rows, enabled);
        return {state,video,rows,media};
    };
    window[key].dispose = () => {
        observer.disconnect();
        artwork?.clear();
        delete window[key];
    };
    return window[key](streamArt);
}
