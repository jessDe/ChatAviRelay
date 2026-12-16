{
    rows:"yt-live-chat-text-message-renderer,yt-live-chat-paid-message-renderer,yt-live-chat-paid-sticker-renderer,yt-live-chat-membership-item-renderer,yt-live-chat-sponsorships-gift-purchase-announcement-renderer",
    ready:"yt-live-chat-item-list-renderer #items,yt-live-chat-text-message-renderer",
    notice() {
        if (location.pathname!=="/live_chat") return;
        const text = document.body?.innerText.slice(0,1000) || "";
        if (/disabled|chat (?:is )?(?:unavailable|turned off)|chat is not available/i.test(text) ||
            document.querySelector("#chat-disabled-message:not([hidden])")) return "disabled";
        if (/before you continue|sign in to confirm/i.test(text)) return "action";
    },
    video() {
        if (location.pathname==="/live_chat") return;
        const page=new URL(location.href);
        const link=document.querySelector("link[rel=canonical]")?.href;
        return page.searchParams.get("v") || document.querySelector("meta[itemprop=videoId]")?.content ||
            (link ? new URL(link).searchParams.get("v") : undefined);
    },
    id: row=>row.id,
    deleted: row=>row.matches("[is-deleted],[deleted]") || !!row.querySelector("#deleted-state:not([hidden]):not(:empty)"),
    read(row,parts) {
        const name=row.querySelector("#author-name");
        const amount=row.querySelector("#purchase-amount,#purchase-amount-chip,#header-subtext");
        const body=parts([row.querySelector("#message")]);
        if (amount?.textContent.trim()) body.unshift({text:amount.textContent.trim()+" "});
        if (!body.length && row.matches("yt-live-chat-membership-item-renderer")) body.push({text:"New member"});
        return {name,parts:body,highlight:!row.matches("yt-live-chat-text-message-renderer")};
    }
}
