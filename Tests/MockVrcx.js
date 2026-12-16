const assert = require("node:assert/strict");
const playerList = new Map(["self", "one", "two", "three", "four", "five", "six"].map(id => [id, {}]));
const cachedProfiles = new Map([
    ["self", { bioLinks: ["https://twitch.tv/mychannel"] }],
    ["one", { bioLinks: ["https://www.Twitch.tv/Some_One/?ref=abc", "https://twitch.tv.evil/other",
        "https://evil.com/twitch.tv/fake", "https://twitch.tv/videos/123", "https://twitch.tv/directory"] }],
    ["two", { bioLinks: ["https://kick.com/Some_One?ref=tracking", "https://youtube.com/@Example/live",
        "https://www.tiktok.com/@Alice/live", "https://fansly.com/Live/Example", "kick.com.evil/fake",
        "https://kick.com/browse", "fansly.com/chatroom/1234", "twitch.tv/some_one", "https://m.twitch.tv/stream2#about", "https://linktr.ee/skip"] }],
    ["four", { bioLinks: ["https://Linktr.ee/Creator/?ref=tracking", "https://example.carrd.co/#about",
        "https://linktr.ee.evil/other", "https://beacons.ai@evil.com/other", "https://solo.to/first/second",
        "https://bio.link/example"] }],
    ["five", { bioLinks: ["https://linktr.ee/skip_with_memo"] }]
]);
const cachedUsers = new Map([
    ["self", { note: "twitch.tv/selfnote" }],
    ["one", { note: "Private text (https://www.Twitch.tv/Example_9/?ref=tracking). twitch.tv/some_one" }],
    ["two", { note: "", $memo: "twitch.tv/stream2 kick.com/Friend. https://youtube.com/watch?v=AbCDEFG_H-1&ref=tracking tiktok.com/@Other fansly.com/Guest" }],
    ["three", { note: "twitch.tv.evil/ignored evil.twitch.tv/ignored https://bad.test/twitch.tv/wrong " +
        "https://twitch.tv/videos/123 twitch.tv/login twitch.tv/bad-name https://bad.test/?url=twitch.tv/nested" }],
    ["five", { $memo: "Another line\n<twitch.tv/Memo_Only> and twitch.tv/second_memo." }],
    ["absent", { note: "twitch.tv/absent" }]
]);
const notes = new Map([["two", "twitch.tv/cleared"], ["six", "https\u02f8\u2044\u2044twitch\u2024tv\u2044From_sync"]]);
if (!JSON.parse(process.argv[3]).Notes) {
    // The disabled mode must not read any private fields.
    for (const record of cachedUsers.values())
        for (const key of ["note", "$memo"])
            Object.defineProperty(record, key, { get() { throw new Error("Read disabled note"); } });
}
global.window = {
    $pinia: {
        friend: { friends: new Map([["two", { state: "online" }], ["absent", { state: "online" }]]) },
        game: { isGameRunning: true },
        user: { currentUser: { id: "self" }, cachedProfiles, cachedUsers, state: { notes } },
        location: { lastLocation: { location: "test", playerList } },
        vrcx: { ipcEvent(packet) { return packet; } }
    },
    AppApi: { SendIpc(MsgType, Data) {
        assert(!Data.includes("some_one"));
        process.stdout.write(JSON.stringify({ Type: "VrcxMessage", MsgType, Data }) + "\0");
    } }
};
require(process.argv[2]);
const encrypt = crypto.subtle.encrypt.bind(crypto.subtle);
crypto.subtle.encrypt = function (algorithm, key, data) {
    const text = new TextDecoder().decode(data);
    for (const secret of ["Private text", "Another line", "tracking", "twitch.tv/", "kick.com/", "youtube.com/", "fansly.com/", "tiktok.com/"])
        assert(!text.includes(secret));
    return encrypt(algorithm, key, data);
};
assert.equal(window.$pinia.vrcx.ipcEvent("unrelated"), "unrelated");
window.$pinia.vrcx.ipcEvent(process.argv[3]);
