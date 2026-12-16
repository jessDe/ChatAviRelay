"use strict";
const tabId = Number(new URLSearchParams(location.search).get("tab"));
const form = document.querySelector("#pair");
const code = document.querySelector("#code");
const stop = document.querySelector("#stop");
const statusLine = document.querySelector("#status");
let path, sharing;

// This function runs in the extension's isolated world. The relay embeds its
// standard Fansly reader here when exporting the extension.
function readChat(room, streamArt) {
    if (!/^https:\/\/(www\.)?fansly\.com$/.test(location.origin) ||
        location.pathname.replace(/\/$/, "") !== room) return null;
    clearTimeout(window.__chatAviIdle);
    if (window.__chatAviRoom !== room) window.__chatAviReader1?.dispose();
    window.__chatAviRoom = room;
    window.__chatAviIdle = setTimeout(() => window.__chatAviReader1?.dispose(), 10000);
    const batch = /*READER*/ null;
    // Do not forward URLs from the signed-in page, including signed image links.
    for (const row of batch.rows) for (const part of row.parts || []) delete part.image;
    return batch;
}

async function setup() {
    try {
        const tab = await chrome.tabs.get(tabId);
        const url = new URL(tab.url);
        if (!/^https:\/\/(www\.)?fansly\.com$/.test(url.origin) ||
            !/^\/(live\/[\w.-]+|chatroom\/[0-9]+)\/?$/.test(url.pathname)) throw Error();
        path = url.pathname.replace(/\/$/, "");
        document.querySelector("#room").textContent = "Fansly · " + path.slice(1);
        code.focus();
    } catch {
        form.hidden = true;
        statusLine.textContent = "Open a Fansly live stream or chatroom and click the extension on that tab.";
    }
}

form.onsubmit = async event => {
    event.preventDefault();
    const match = /^(\d{5})-([A-F0-9]{32})$/.exec(code.value.trim());
    if (!path || !match || +match[1] < 49152 || +match[1] > 65535) {
        statusLine.textContent = "Copy the room code from the Fansly tab in ChatAvi Relay.";
        return;
    }
    const session = sharing = new AbortController();
    let streamArt = false;
    const send = async batch => {
        const response = await fetch("http://127.0.0.1:" + match[1] + "/chatavi/", {
            method: "POST", credentials: "omit", redirect: "error", signal: session.signal,
            headers: {"X-ChatAvi-Key":match[2], "X-ChatAvi-Room":path},
            body: batch ? JSON.stringify(batch) : ""
        });
        if (response.status === 409) throw Error("room");
        if (response.status !== 204) throw Error("relay");
        streamArt = response.headers.get("X-ChatAvi-Art") === "1";
    };
    form.hidden = true;
    stop.hidden = false;
    code.value = "";
    statusLine.textContent = "Pairing…";
    try {
        await send(); // Confirm the exact room before reading any messages.
        while (!session.signal.aborted) {
            const [frame] = await chrome.scripting.executeScript({target:{tabId}, func:readChat, args:[path,streamArt]});
            if (!frame?.result) throw Error("tab");
            await send(frame.result);
            statusLine.textContent = frame.result.state === "ready" ?
                "Sharing chat. Keep both windows open." : "Paired. Check sign-in and live chat on the Fansly tab.";
            await new Promise(resolve => setTimeout(resolve, 750));
        }
    } catch (error) {
        if (session.signal.aborted) return;
        statusLine.textContent = error.message === "room" ? "This code belongs to another room." :
            error.message === "tab" ? "The tab left the selected chat. Sharing stopped." :
            "Check the live tab and copy a fresh room code from the relay.";
    } finally {
        if (sharing === session) {
            sharing = null;
            form.hidden = false;
            stop.hidden = true;
        }
    }
};
stop.onclick = () => {
    sharing?.abort();
    statusLine.textContent = "Sharing stopped.";
};
setup();
