(() => {
    const dropPrefix = "ss-drop:";
    let currentZone = null;

    function zoneFrom(event) {
        return event.target && event.target.closest ? event.target.closest("[data-drop-zone]") : null;
    }

    document.addEventListener("dragover", event => {
        event.preventDefault();
        const zone = zoneFrom(event);
        if (currentZone && currentZone !== zone) currentZone.classList.remove("drag-over");
        currentZone = zone;
        if (zone) zone.classList.add("drag-over");
    });

    document.addEventListener("dragleave", event => {
        const zone = zoneFrom(event);
        if (zone && (!event.relatedTarget || !zone.contains(event.relatedTarget))) zone.classList.remove("drag-over");
    });

    document.addEventListener("drop", event => {
        event.preventDefault();
        if (currentZone) currentZone.classList.remove("drag-over");
        const zone = zoneFrom(event);
        if (!zone || !window.chrome || !window.chrome.webview || !event.dataTransfer || !event.dataTransfer.files) return;
        const message = dropPrefix + zone.getAttribute("data-drop-zone");
        if (event.dataTransfer.files.length === 0) {
            window.chrome.webview.postMessage(message);
            return;
        }

        window.chrome.webview.postMessageWithAdditionalObjects(message, event.dataTransfer.files);
    });
})();
