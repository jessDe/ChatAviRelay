() => {
    // Capture only the media of accepted live-chat rows. All URLs stay in
    // this page. The relay receives fixed-size BGRA samples, never page HTML.
    const queued = [], ready = [], recent = new Map();
    const prefix = crypto.randomUUID?.() || String(Date.now());
    let serial = 0, active = 0, epoch = 0;

    function snapshot(image) {
        const w = image.videoWidth || image.naturalWidth || image.displayWidth;
        const h = image.videoHeight || image.naturalHeight || image.displayHeight;
        if (!w || !h) throw Error("No frame");
        const canvas = document.createElement("canvas");
        canvas.width = canvas.height = 64;
        const scale = 64 / Math.max(w, h);
        const context = canvas.getContext("2d");
        context.drawImage(image, (64-w*scale)/2, (64-h*scale)/2, w*scale, h*scale);
        const data = context.getImageData(0,0,64,64).data;
        for (let i=0; i<data.length; i+=4) {
            const red = data[i];
            data[i] = data[i+2];
            data[i+2] = red;
        }
        return btoa(String.fromCharCode(...data));
    }

    async function sampleVideo(blob, frames, signal) {
        const clip = document.createElement("video");
        clip.muted = true;
        const url = URL.createObjectURL(blob);
        function wait(event) {
            return new Promise((resolve, reject) => {
                clip.addEventListener(event, resolve, {once:true});
                clip.onerror = reject;
                signal.addEventListener("abort", reject, {once:true});
            });
        }
        try {
            const loaded = wait("loadeddata");
            clip.src = url;
            await loaded;
            frames.add(snapshot(clip));
            if (!Number.isFinite(clip.duration)) return;
            for (const fraction of [1/3, 2/3]) {
                const done = wait("seeked");
                clip.currentTime = clip.duration * fraction;
                await done;
                frames.add(snapshot(clip));
            }
        } finally {
            clip.removeAttribute("src");
            clip.load();
            URL.revokeObjectURL(url);
        }
    }

    async function sample(blob, frames, signal) {
        if (blob.type.startsWith("video/")) return sampleVideo(blob, frames, signal);
        if (!blob.type.startsWith("image/")) return;
        if (typeof ImageDecoder !== "undefined" && await ImageDecoder.isTypeSupported(blob.type)) {
            const decoder = new ImageDecoder({type:blob.type, data:await blob.arrayBuffer()});
            try {
                await decoder.tracks.ready;
                const count = decoder.tracks.selectedTrack.frameCount;
                for (let i=0; i<Math.min(3,count); i++) {
                    if (signal.aborted) break;
                    const {image} = await decoder.decode({frameIndex:Math.floor(i*count/Math.min(3,count))});
                    try { frames.add(snapshot(image)); } finally { image.close(); }
                }
            } finally { decoder.close(); }
        } else {
            const image = await createImageBitmap(blob);
            try { frames.add(snapshot(image)); } finally { image.close(); }
        }
    }

    async function capture({node, src, id, version}) {
        // Angular can insert the embed before it mounts the img or video.
        let element = node?.matches("img,video") ? node : null;
        for (let tries=0; !src && tries<16; tries++) {
            if (version !== epoch || !node?.isConnected) return;
            element = node.matches("img,video") ? node : node.querySelector("img,video");
            src = element?.currentSrc || element?.src;
            if (!src) await new Promise(resolve => setTimeout(resolve,125));
        }
        if (!src || version !== epoch) return;
        const frames = new Set();
        try {
            const url = new URL(src, location.href);
            if (url.protocol === "https:" && !url.port && !url.username && !url.password &&
                /(^|\.)(klipy\.com|tenor\.com|giphy\.com|fansly\.com)$/i.test(url.hostname)) {
                const signal = AbortSignal.timeout(6000);
                const response = await fetch(url, {credentials:"omit",referrerPolicy:"no-referrer",signal,redirect:"error"});
                const limit = 6*1024*1024;
                if (response.ok && Number(response.headers.get("content-length")) <= limit) {
                    const reader = response.body.getReader(), chunks = [];
                    let size = 0;
                    while (true) {
                        const {done, value} = await reader.read();
                        if (done) break;
                        if ((size += value.length) > limit) { await reader.cancel(); throw Error("Too large"); }
                        chunks.push(value);
                    }
                    const type = response.headers.get("content-type")?.split(";")[0];
                    await sample(new Blob(chunks, {type}), frames, signal);
                } else await response.body?.cancel();
            }
        } catch { /* The displayed element may still be readable. */ }
        if (!frames.size && element) {
            try { frames.add(snapshot(element)); } catch { /* Keep the fallback label. */ }
        }
        if (frames.size && version === epoch && ready.length < 12)
            ready.push({id, frames:Array.from(frames)});
    }

    function pump() {
        while (active < 2 && queued.length) {
            active++;
            capture(queued.shift()).catch(()=>{}).finally(() => { active--; pump(); });
        }
    }

    function clear() {
        epoch++;
        queued.length = ready.length = 0;
        recent.clear();
    }
    return {
        clear,
        drain(rows, enabled) {
            if (!enabled) clear();
            for (const row of rows) for (const part of row.parts || []) {
                const node = part.media, src = part.image;
                delete part.image;
                delete part.media;
                if (!enabled || (!node && !src)) continue;
                const el = node?.matches("img,video") ? node : node?.querySelector("img,video");
                const key = src || el?.currentSrc || el?.src || node;
                if (recent.has(key)) { part.art = recent.get(key); continue; }
                if (queued.length >= 12) continue;
                part.art = prefix + "-" + (++serial);
                recent.set(key, part.art);
                if (recent.size > 24) recent.delete(recent.keys().next().value);
                queued.push({node,src,id:part.art,version:epoch});
            }
            pump();
            return ready.splice(0,2);
        }
    };
}
