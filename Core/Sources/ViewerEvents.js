// Executed in the selected channel's two Twitch popouts by the relay.
(() => {
    const text = node => node?.textContent?.trim() || "";
    const status = state => ({ state });
    if (!navigator.onLine) return status("unavailable");
    const root = document.querySelector("#root");
    if (!root?.firstElementChild) return status("loading");
    const waiting = () => {
        if (root.querySelector('[data-a-target*="consent-banner"],[data-test-selector*="consent-banner"]'))
            return status("consent");
        if (root.querySelector('[data-a-target="core-error-message"],[data-test-selector="error-message"]'))
            return status("unavailable");
        return status("idle");
    };

    const pollPage = location.pathname.replace(/\/$/, "").endsWith("/poll");
    function readPoll() {
        const headers = [...root.querySelectorAll('[data-test-selector="header"]')];
        const header = headers.find(node => /^(current poll|poll ended)$/i.test(text(node))) || (pollPage && headers[0]);
        if (!header) return waiting();
        let panel = header.parentElement;
        while (panel && !panel.querySelector('[role="progressbar"] [data-test-selector="title"]'))
            panel = panel.parentElement;
        const bars = [...(panel?.querySelectorAll('[role="progressbar"]') || [])]
            .filter(bar => bar.querySelector('[data-test-selector="title"]'));
        const title = text(header.nextElementSibling);
        const final = bars.some(bar => bar.querySelector(".choice-progress__fill--winner")) ||
            /poll ended/i.test(text(header));
        if (!title || bars.length < 2 || bars.length > 5) return status("unreadable");
        const choices = bars.map(bar => text(bar.querySelector('[data-test-selector="title"]')) || bar.getAttribute("aria-label")?.trim());
        const labels = bars.map(bar => bar.querySelector('[data-test-selector="count" i]')?.innerText.trim() || "");
        const percentages = labels.map(label => {
            const match = /^(\d{1,3}(?:[.,]\d+)?)\s*%/.exec(label);
            return match ? Math.round(Number(match[1].replace(",", "."))) : null;
        });
        const counts = bars.map((bar,i) => {
            const match = /\(([\d,\s]+)\)\s*$/.exec(labels[i]);
            const value = match ? match[1].replace(/[,\s]/g, "") : bar.getAttribute("aria-valuenow");
            return /^\d+$/.test(value) && Number.isSafeInteger(Number(value)) ? Number(value) : null;
        });
        const votes = counts.every(value => value !== null) ? counts : null;
        const shown = percentages.every(value => value !== null && value <= 100) &&
            (percentages.some(value => value > 0) || !votes?.some(count => count > 0)) ? percentages : null;
        if (choices.some(choice => !choice) || (!votes && !shown))
            return status("unreadable");
        // Twitch sorts the choices when voting ends. The label's "for" stays the same.
        const ids = bars.map((bar, i) => bar.querySelector("label[for]")?.htmlFor || choices[i]);
        return { state: final ? "final" : "active", id: JSON.stringify([title, ids.sort()]),
            title, choices, votes, percentages: shown };
    }

    const poll = readPoll();
    if (pollPage) return poll;
    const train = readTrain();
    if (poll.state === "active" || poll.state === "final") train.chatPoll = poll;
    return train;

    function readTrain() {
        // Read only the event widget. A user's chat message can contain identical text.
        const trainName = /(?:hype|heist|treasure|golden kappa|shared)\s+train/i;
        for (const bar of root.querySelectorAll('[role="progressbar"][aria-valuenow]')) {
            const region = bar.closest('[role="region"],[data-test-selector*="hype-train" i],[data-a-target*="hype-train" i]');
            const label = bar.getAttribute("aria-label") || "";
            const regionName = region?.getAttribute("aria-label") || "";
            if (!trainName.test(label) && !trainName.test(regionName) &&
                !region?.matches('[data-test-selector*="hype-train" i],[data-a-target*="hype-train" i]')) continue;
            // Reward delivery meters can coexist with the level meter.
            const level = /\b(?:level|lvl\.?)\s*(\d+)/i.exec(label) ||
                (bar.matches('[class*="track--"]') && /\b(?:level|lvl\.?)\s*(\d+)/i.exec(text(bar.parentElement?.parentElement)));
            const max = Number(bar.getAttribute("aria-valuemax"));
            const value = Number(bar.getAttribute("aria-valuenow"));
            if (level && +level[1] > 0 && max > 0 && Number.isFinite(value))
                return { state: "active", level: +level[1], progress: Math.max(0, Math.min(1, value / max)) };
        }
        let hasBanner = false;
        const banners = root.querySelectorAll('[role="region"][aria-label],[data-test-selector*="hype-train" i],[data-a-target*="hype-train" i]');
        for (const banner of banners) {
            if (!trainName.test(banner.getAttribute("aria-label") || "") &&
                !banner.matches('[data-test-selector*="hype-train" i],[data-a-target*="hype-train" i]')) continue;
            hasBanner = true;
            // Some banner layouts display a level, a percentage and a countdown as text.
            const visible = banner.innerText || "";
            const meter = /\b(?:level|lvl\.?)\s*(\d+)\s*[·:|–-]?\s*(\d+(?:\.\d+)?)\s*%/i.exec(visible);
            if (meter && +meter[1] > 0 && /\b\d{1,2}:\d{2}\b/.test(visible) && !/record|success|ended/i.test(visible))
                return { state: "active", level: +meter[1], progress: Math.min(1, +meter[2] / 100) };
        }
        return hasBanner ? status("transition") : waiting();
    }
})()
