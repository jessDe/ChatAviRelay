{
    rows:"[data-e2e='chat-message']",
    ready:"[data-e2e='chat-message'] [data-e2e='message-owner-name'],[data-e2e='chat-input']",
    ended:"[data-e2e='live-ended'],[data-e2e='live-end']",
    id: row=>row.getAttribute("data-message-id") || row.getAttribute("data-msg-id"),
    read(row,parts,after) {
        const name=row.querySelector("[data-e2e='message-owner-name'],[class*='MessageOwnerName'],[class*='UserName'],a[href^='/@']");
        if (!name) return;
        const text=row.querySelector("[data-e2e='chat-message-text'],[data-e2e='message-text'],[class*='SpanMessageText']");
        const body=parts(text?[text]:after(row,name));
        if(body.length) body[0].text=body[0].text.replace(/^\s*[:：]\s*/,"");
        return {name,parts:body,user:row.querySelector('a[href^="/@"]')?.getAttribute("href")?.slice(2)};
    }
}
