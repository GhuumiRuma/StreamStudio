// Small UI helpers loaded as an ES module by Blazor components.

let undoHandler = null;

function isTextTarget(target) {
    if (!target) return false;
    if (target.isContentEditable) return true;
    const tag = (target.tagName || "").toLowerCase();
    if (tag === "textarea" || tag === "select") return true;
    if (tag === "input") {
        const type = (target.type || "text").toLowerCase();
        return !["button", "checkbox", "radio", "range", "color", "submit", "reset"].includes(type);
    }
    // Fluent UI web components keep their input inside a shadow root.
    return tag.startsWith("fluent-") && /text|search|number|area|combobox|autocomplete/.test(tag);
}

// Ctrl+Z undoes; Ctrl+Y and Ctrl+Shift+Z redo. Text fields keep their own undo.
export function registerUndoShortcut(dotnet) {
    unregisterUndoShortcut();
    undoHandler = async event => {
        // The picture editor marks keys as handled while something is being dragged.
        if (event.defaultPrevented || !(event.ctrlKey || event.metaKey) || event.altKey) return;
        const undo = event.code === "KeyZ" && !event.shiftKey;
        const redo = (event.code === "KeyY" && !event.shiftKey) || (event.code === "KeyZ" && event.shiftKey);
        if (!undo && !redo) return;
        if (isTextTarget(event.composedPath ? event.composedPath()[0] : event.target)) return;
        event.preventDefault();
        try { await dotnet.invokeMethodAsync(undo ? "UndoFromShortcut" : "RedoFromShortcut"); } catch { /* app closing */ }
    };
    document.addEventListener("keydown", undoHandler);
}

export function unregisterUndoShortcut() {
    if (undoHandler) document.removeEventListener("keydown", undoHandler);
    undoHandler = null;
}

// Keeps keyboard focus inside the page after an item is removed (e.g. focus the next card).
export function focusElement(selector) {
    const element = document.querySelector(selector);
    if (element && element.focus) element.focus();
}

// New pages start at the top of the scrolling content area.
export function scrollToTop(selector) {
    const element = document.querySelector(selector);
    if (element) element.scrollTop = 0;
}

// Brings a freshly opened panel into view and moves keyboard focus into it.
export function revealElement(selector, focusSelector) {
    const element = document.querySelector(selector);
    if (!element) return;
    element.scrollIntoView({ block: "nearest", behavior: "smooth" });
    const target = focusSelector ? element.querySelector(focusSelector) : null;
    if (target && target.focus) target.focus({ preventScroll: true });
}
