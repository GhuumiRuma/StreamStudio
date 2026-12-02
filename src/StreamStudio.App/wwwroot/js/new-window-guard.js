// Turns the page's own new-window requests (a link that asks for a new window, and window.open) into a visit to the
// address in this window, where the app checks it against the link policy. The page is served with a sandbox that makes
// the browser refuse new windows, so without this such a link would do nothing.
//
// This script is not what keeps a bad address from Windows, and no script could be: it never sees a form that asks for a
// new window, a link or window.open inside a frame, or another window's open(). The sandbox and the window taking
// BlazorWebView's own new-window handler off do that (MainWindow.xaml.cs, Shell/WebViewNewWindowTakeover.cs).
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
            if (url.protocol !== "javascript:" && url.protocol !== "data:" && url.protocol !== "vbscript:") location.assign(url.href);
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
