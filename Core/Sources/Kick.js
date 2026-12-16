{
    rows:"[data-chat-entry], [data-index]:not(:has([data-chat-entry],.chat-entry)):not([data-chat-entry] *), .chat-entry:not([data-chat-entry] *)",
    ready:"#chatroom-messages,[data-testid='chatroom-messages'],[data-chat-entry],[data-testid='chat-input'],[data-input='true']",
    id: row=>row.getAttribute("data-message-id") || row.id || (row.getAttribute("data-chat-entry")?.length>8 ? row.getAttribute("data-chat-entry") : null),
    deleted: row=>row.matches("[data-deleted=true]") || !!row.querySelector("[data-testid='deleted-message'],.chat-entry-deleted"),
    read(row,parts,after) {
        const name=row.querySelector(".chat-entry-username,button.font-bold,button[data-prevent-expand],button[title],.chat-message-identity a");
        if (!name) return;
        const text=row.querySelector(".chat-entry-content,.chat-message-content,[data-testid='chat-message-content']");
        const body=parts(text?[text]:after(row,name));
        if(body.length) body[0].text=body[0].text.replace(/^\s*:\s*/,"");
        return {name,parts:body,user:name.title || undefined};
    }
}
