// Evaluate only on a validated stream page. A chat input, replay or
// scheduled stream alone is not proof of a current broadcast.
(() => {
    const find = selector => document.querySelector(selector);
    const visible = selector => Array.from(document.querySelectorAll(selector))
        .some(node => node.getClientRects().length && !node.closest('[hidden],[aria-hidden=true]'));
    if (location.hostname === "www.youtube.com") {
        const player = find("#movie_player")?.getPlayerResponse?.();
        const details = player?.videoDetails;
        if (details?.isUpcoming || details?.isLiveContent === false ||
            player?.microformat?.playerMicroformatRenderer?.liveBroadcastDetails?.endTimestamp ||
            find("meta[itemprop=endDate]")?.content) return false;
        if (details?.isLive === true) return true;
        if (visible(".ytp-live .ytp-live-badge") && !visible(".ytp-offline-slate")) return true;
        return null;
    }
    if (visible("app-age-gate-modal, app-login-modal, .chat-guest-gate")) return null;
    if (visible("[data-e2e=live-ended], [data-e2e=live-end], [data-testid=stream-offline], [data-testid=offline-banner]"))
        return false;
    // Restrict text checks to the player. A chat message saying "offline"
    // must not make the relay leave the room.
    const banner = find("[data-e2e=live-end-container], [data-testid=video-player], app-live-stream-player, .vjs-modal-dialog");
    if (banner && /^(?:offline|(?:this )?(?:live )?stream (?:has )?ended|live has ended|currently offline)$/i.test(banner.innerText?.trim()))
        return false;
    const videos = Array.from(document.querySelectorAll("video"));
    const playing = videos.some(video => !video.error && video.readyState >= 2 && video.duration === Infinity);
    if (location.hostname === "kick.com") {
        if (playing && find("#chatroom-messages, [data-testid=chatroom-messages], [data-chat-entry]")) return true;
        if (visible("[data-testid=offline-screen], [data-state=offline]")) return false;
        if (visible("[data-testid=video-player] [data-testid=live-badge], [data-testid=video-player][data-state=live]") && videos.length) return true;
    } else if (location.hostname === "www.tiktok.com") {
        if (playing && find("[data-e2e=chat-input], [data-e2e=chat-message], [data-e2e=live-room]")) return true;
    } else if (location.hostname === "fansly.com" && playing && find("app-chat-room")) return true;
    return null;
})()
