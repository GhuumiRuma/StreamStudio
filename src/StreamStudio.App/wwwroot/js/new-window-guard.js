// The browser control opens every new-window request in Windows without looking at the address. So a link meant for a
// new window, and window.open, are sent to this window instead, where the app checks the address first.
(() => {
    const thisWindow = new Set(["", "_self", "_parent", "_top"]);

    function linkFrom(event) {
        for (const node of event.composedPath()) {
            if (node instanceof Element && node.matches("a[href], area[href]")) return node;
        }

        return null;
    }

    function openHere(address) {
        try {
            const url = new URL(address, document.baseURI);
            if (url.protocol !== "javascript:") location.assign(url.href);
        } catch {
            // Not an address, so there is nothing to open.
        }
    }

    function onLinkActivated(event) {
        if (event.type === "auxclick" && event.button !== 1) return;
        const link = linkFrom(event);
        if (!link) return;
        const target = (link.getAttribute("target") ?? document.querySelector("base[target]")?.getAttribute("target") ?? "").toLowerCase();
        const plain = event.type === "click" && !event.ctrlKey && !event.shiftKey && !event.metaKey;
        if (plain && thisWindow.has(target)) return;
        event.preventDefault();
        openHere(link.getAttribute("href"));
    }

    document.addEventListener("click", onLinkActivated, true);
    document.addEventListener("auxclick", onLinkActivated, true);
    window.open = address => {
        if (address) openHere(String(address));
        return null;
    };
})();
