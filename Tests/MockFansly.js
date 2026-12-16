// Run the exported extension in two isolated JS contexts, without a real browser or account.
const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const manifest = JSON.parse(fs.readFileSync("manifest.json", "utf8"));
assert.deepEqual(manifest.permissions, ["activeTab", "scripting"]);
assert.deepEqual(manifest.host_permissions, ["http://127.0.0.1/*"]);
new vm.Script(fs.readFileSync(manifest.background.service_worker, "utf8"));

function message(id, secret) {
    const name = {textContent: "Example", style: {}};
    const image = {nodeType: 1, matches: s => s === "img" || s === "img,video", alt: "wave", src: "https://example.test/private"};
    const embed = {
        isConnected:true, matches: s => s.includes("app-embedded-content"),
        querySelector: () => ({naturalWidth:80, naturalHeight:60, src:"https://example.test/hidden"})
    };
    const content = {
        querySelector: s => s.includes("appaccountcard") ? name : s.includes(".fa-check") && id === "gif" ? {} : null,
        querySelectorAll: s => id === "gif" ? (s.includes("app-embedded-content") ? [embed] : []) : [{nodeType: 3, data: id}, image]
    };
    return {
        isConnected: true, closest: () => null, matches: () => secret,
        getAttribute: () => id, querySelector: s => s.includes("message-content") ? content : null
    };
}

async function share(url, status, enabled = true) {
    const requests = [], fields = {};
    let reads = 0;
    for (const id of ["#room", "#code", "#pair", "#stop", "#status"]) fields[id] = {focus() {}};
    const page = {
        window: {}, location: new URL(url), crypto: {}, URL, btoa, getComputedStyle: () => ({color: ""}),
        MutationObserver: class { observe() {} disconnect() {} },
        clearTimeout() {}, setTimeout() {},
        document: {
            createElement: () => ({getContext: () => ({
                drawImage() {}, getImageData: () => ({data: new Uint8ClampedArray(64*64*4).fill(255)})
            })}),
            querySelector: () => null,
            querySelectorAll: s => s === "app-chat-room app-chat-room-message" ?
                [message("hello", false), message("secret", true), message("gif", false)] : []
        }
    };
    const chrome = {
        tabs: {get: async () => ({url})},
        scripting: { executeScript: async ({func, args}) => {
            ++reads;
            return [{result: vm.runInNewContext("(" + func + ")(...args)", {...page, args})}];
        }}
    };
    const fetch = async (endpoint, options) => {
        requests.push({endpoint, options});
        if (requests.length === 3) fields["#stop"].onclick();
        return {status, headers:{get: () => enabled ? "1" : "0"}};
    };
    vm.runInNewContext(fs.readFileSync("share.js", "utf8"), {
        URLSearchParams, URL, AbortController, chrome, fetch, location:{search:"?tab=7"},
        setTimeout: fn => fn(), document:{querySelector: id => fields[id]}
    });
    await new Promise(resolve => setImmediate(resolve));
    fields["#code"].value = "51234-" + "A".repeat(32);
    await fields["#pair"].onsubmit({preventDefault() {}});
    return {requests, reads};
}

(async () => {
    const live = "https://fansly.com/live/example";
    assert.equal((await share("https://fansly.com/messages", 204)).requests.length, 0);
    assert.equal((await share("https://fansly.com.example.test/live/example", 204)).requests.length, 0);
    assert.equal((await share(live, 409)).reads, 0);
    const {requests, reads} = await share(live, 204);
    assert.equal(reads, 2);
    assert.equal(requests.length, 3);
    assert.equal(requests[0].options.body, "");
    const {endpoint, options} = requests[1];
    assert.equal(endpoint, "http://127.0.0.1:51234/chatavi/");
    assert.equal(options.credentials, "omit");
    assert.equal(options.headers["X-ChatAvi-Room"], "/live/example");
    const {rows} = JSON.parse(options.body);
    assert.equal(rows.length, 2);
    assert.deepEqual(rows[0].parts.map(p => p.text), ["hello", "wave"]);
    assert.equal(rows[1].verified, true);
    assert.equal(rows[1].parts[0].text, "[GIF]");
    assert.ok(!options.body.includes("example.test"));
    const media = requests.slice(1).flatMap(r => JSON.parse(r.options.body).media);
    assert.equal(media.length, 1);
    assert.equal(media[0].id, rows[1].parts[0].art);
    assert.equal(Buffer.from(media[0].frames[0], "base64").length, 64*64*4);
    const off = await share(live, 204, false);
    const plain = JSON.parse(off.requests[1].options.body);
    assert.deepEqual(plain.media, []);
    assert.deepEqual(plain.rows[1].parts, [{text:"[GIF]"}]);
})().catch(error => { console.error(error); process.exitCode = 1; });
