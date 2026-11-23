// Tells the app about script problems in its own page, so they land in the log on this PC (never anywhere else).
// The app keeps the kind, the file's name, the position and a short message; it caps how many it writes.
(() => {
    const prefix = "ss-script-problem:";
    const limit = 20;
    let sent = 0;

    function report(kind, message, file, line, column) {
        if (sent >= limit) return;
        sent++;
        const body = JSON.stringify({
            kind,
            message: String(message ?? "").slice(0, 300),
            file: String(file ?? "").slice(0, 300),
            line: line | 0,
            column: column | 0,
        });
        try {
            window.chrome?.webview?.postMessage(prefix + body);
        } catch {
            // Nothing to tell: the page is going away.
        }
    }

    window.addEventListener("error", event => report("error", event.message, event.filename, event.lineno, event.colno));
    window.addEventListener("unhandledrejection", event => {
        const reason = event.reason;
        report("promise", reason && reason.message ? reason.message : String(reason), "", 0, 0);
    });
})();
