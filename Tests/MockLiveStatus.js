const assert = require("node:assert/strict");
const vm = require("node:vm");
const script = new vm.Script(require("node:fs").readFileSync(0, "utf8"));

function check(hostname, elements, expected) {
    const matches = selector => selector.split(", ").flatMap(key => elements[key] ? [elements[key]] : []);
    const document = { querySelectorAll: matches, querySelector: selector => matches(selector)[0] };
    assert.equal(script.runInNewContext({location: {hostname}, document}), expected, hostname);
}

const video = {readyState: 3, duration: Infinity};
const visible = {getClientRects: () => [1], closest: () => null};
const youtube = videoDetails => ({"#movie_player": {getPlayerResponse: () => ({videoDetails})}});
check("www.youtube.com", youtube({isLive: true}), true);
check("www.youtube.com", youtube({isUpcoming: true}), false);
check("www.youtube.com", youtube({isLiveContent: false}), false);
check("www.youtube.com", {}, null);
check("kick.com", {"#chatroom-messages": {}}, null);
check("kick.com", {"#chatroom-messages": {}, video}, true);
check("kick.com", {"[data-testid=offline-banner]": visible}, false);
check("www.tiktok.com", {"[data-e2e=chat-input]": {}, video}, true);
check("www.tiktok.com", {"[data-e2e=live-ended]": visible}, false);
check("fansly.com", {"app-chat-room": {}, video}, true);
check("fansly.com", {"app-chat-room": {}, video, "app-age-gate-modal": visible}, null);
check("fansly.com", {"app-chat-room": {}, video: {readyState: 3, duration: 35}}, null);
