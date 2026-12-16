{
    // Fansly can mount an inbox next to the stream. Only read livestream rows.
    rows: "app-chat-room app-chat-room-message",
    ready: "app-chat-room app-chat-room-message, app-chat-room .message-input-container",
    path: location.pathname,
    defer: true,
    artwork: /*FANSLY_ART*/ null,
    blocked: () => !!document.querySelector("app-age-gate-modal, app-login-modal, app-chat-room .chat-guest-gate"),
    id: row => row.getAttribute("data-message-id") || row.getAttribute("data-chat-room-message-id"),
    deleted: row => !!row.querySelector(".deleted-message"),
    read(row, parts) {
        const content = row.querySelector(".message-wrapper > .message-content");
        if (!content || !row.isConnected || row.closest("[hidden],[aria-hidden=true]")) return;
        // The secret icon is also used on creator messages visible only to the host.
        if (row.matches("[data-private=true]") || row.querySelector(".private-badge, .fa-user-secret, .deleted-message")) return;
        const account = content.querySelector(":scope > app-account-username");
        const name = account?.querySelector(".display-name, .username") || account ||
            content.querySelector(":scope > span[appaccountcard]");
        if (!name) return;
        // GIFs sit beside text. Only take media in the message body, never
        // account pictures, favorite controls or other parts of the page.
        const nodes = content.querySelectorAll(":scope > .message-text, :scope > br, :scope > a[href], " +
            ":scope > img, :scope > app-gif-provider-embed, :scope > app-chat-room-emote, :scope > app-embedded-content");
        const body = [];
        for (const node of nodes) {
            if (node.matches?.("app-gif-provider-embed, app-embedded-content, app-chat-room-emote, img")) {
                const icon = node.matches("img, app-chat-room-emote");
                body.push({text:node.alt || (icon ? "[emote]" : "[GIF]"), media:node});
            } else body.push(...parts([node]));
        }
        const link = account?.querySelector("a.username-wrapper[href]")?.getAttribute("href");
        return {name, user: link?.match(/^\/([\w.-]+)\/?$/)?.[1], parts: body.slice(0,100),
            verified: !!content.querySelector(".user-icon2 .fa-check")};
    }
}
