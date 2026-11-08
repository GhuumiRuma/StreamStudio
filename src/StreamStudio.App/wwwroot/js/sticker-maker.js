// The sticker and emote maker: crop a picture, optionally clear its background and shape it, then export PNGs.
// One editor per page. Everything stays on this PC; pictures never leave the app.

let editor = null;

const HANDLE = 14;

function clamp(value, min, max) { return Math.min(max, Math.max(min, value)); }

function loadImage(src) {
    return new Promise((resolve, reject) => {
        const img = new Image();
        img.onload = () => resolve(img);
        img.onerror = () => reject(new Error("That picture could not be opened."));
        img.src = src;
    });
}

function fitSelection(sel, aspect, imgW, imgH) {
    let { x, y, w, h } = sel;
    if (aspect > 0) h = w / aspect;
    w = clamp(w, 8, imgW);
    h = clamp(h, 8, imgH);
    if (aspect > 0) {
        if (w / h > aspect) w = h * aspect; else h = w / aspect;
    }
    x = clamp(x, 0, imgW - w);
    y = clamp(y, 0, imgH - h);
    return { x, y, w, h };
}

function defaultSelection(imgW, imgH, aspect) {
    const w = aspect > 0 ? Math.min(imgW, imgH * aspect) : imgW;
    const h = aspect > 0 ? w / aspect : imgH;
    return { x: (imgW - w) / 2, y: (imgH - h) / 2, w, h };
}

function toImagePoint(e) {
    const rect = editor.canvas.getBoundingClientRect();
    return {
        x: (e.clientX - rect.left) * (editor.img.naturalWidth / rect.width),
        y: (e.clientY - rect.top) * (editor.img.naturalHeight / rect.height),
    };
}

function draw() {
    if (!editor) return;
    const { canvas, img, sel } = editor;
    const ctx = canvas.getContext("2d");
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
    const k = canvas.width / img.naturalWidth;
    ctx.fillStyle = "rgba(0,0,0,0.55)";
    const sx = sel.x * k, sy = sel.y * k, sw = sel.w * k, sh = sel.h * k;
    ctx.fillRect(0, 0, canvas.width, sy);
    ctx.fillRect(0, sy + sh, canvas.width, canvas.height - sy - sh);
    ctx.fillRect(0, sy, sx, sh);
    ctx.fillRect(sx + sw, sy, canvas.width - sx - sw, sh);
    ctx.strokeStyle = "#ffffff";
    ctx.lineWidth = 2;
    ctx.strokeRect(sx, sy, sw, sh);
    ctx.fillStyle = "#ffffff";
    for (const [cx, cy] of [[sx, sy], [sx + sw, sy], [sx, sy + sh], [sx + sw, sy + sh]]) {
        ctx.fillRect(cx - 4, cy - 4, 8, 8);
    }
    renderPreview();
}

function hexToRgb(hex) {
    const m = /^#?([0-9a-f]{6})$/i.exec(hex || "");
    if (!m) return null;
    const n = parseInt(m[1], 16);
    return [(n >> 16) & 255, (n >> 8) & 255, n & 255];
}

// Clears the colour touching the edges of the crop (a flood fill, so the same colour inside the subject stays).
function clearBackground(ctx, width, height, key, tolerance) {
    const image = ctx.getImageData(0, 0, width, height);
    const data = image.data;
    const limit = tolerance * tolerance * 3;
    const seen = new Uint8Array(width * height);
    const stack = [];
    const matches = index => {
        const o = index * 4;
        const dr = data[o] - key[0], dg = data[o + 1] - key[1], db = data[o + 2] - key[2];
        return dr * dr + dg * dg + db * db <= limit;
    };
    const push = (x, y) => {
        const index = y * width + x;
        if (seen[index] || !matches(index)) return;
        seen[index] = 1;
        stack.push(index);
    };
    for (let x = 0; x < width; x++) { push(x, 0); push(x, height - 1); }
    for (let y = 0; y < height; y++) { push(0, y); push(width - 1, y); }
    while (stack.length) {
        const index = stack.pop();
        data[index * 4 + 3] = 0;
        const x = index % width, y = (index - x) / width;
        if (x > 0) push(x - 1, y);
        if (x < width - 1) push(x + 1, y);
        if (y > 0) push(x, y - 1);
        if (y < height - 1) push(x, y + 1);
    }
    ctx.putImageData(image, 0, 0);
}

function shapePath(ctx, width, height, shape) {
    ctx.beginPath();
    if (shape === "circle") {
        ctx.ellipse(width / 2, height / 2, width / 2, height / 2, 0, 0, Math.PI * 2);
    } else {
        const r = Math.min(width, height) * 0.2;
        ctx.roundRect(0, 0, width, height, r);
    }
}

// Draws the crop at the output size, shrinking in halves first so small emotes stay sharp.
function renderCrop(width, height) {
    const { img, sel, options } = editor;
    let source = img;
    let sx = sel.x, sy = sel.y, sw = sel.w, sh = sel.h;
    while (sw / 2 > width * 1.5 && sh / 2 > height * 1.5) {
        const step = document.createElement("canvas");
        step.width = Math.max(1, Math.round(sw / 2));
        step.height = Math.max(1, Math.round(sh / 2));
        const sctx = step.getContext("2d");
        sctx.imageSmoothingQuality = "high";
        sctx.drawImage(source, sx, sy, sw, sh, 0, 0, step.width, step.height);
        source = step; sx = 0; sy = 0; sw = step.width; sh = step.height;
    }
    const out = document.createElement("canvas");
    out.width = width;
    out.height = height;
    const ctx = out.getContext("2d", { willReadFrequently: true });
    ctx.imageSmoothingQuality = "high";
    ctx.drawImage(source, sx, sy, sw, sh, 0, 0, width, height);
    const key = options.clearBackground ? hexToRgb(options.backgroundColor) : null;
    if (key) clearBackground(ctx, width, height, key, options.tolerance);
    if (options.shape !== "none") {
        ctx.globalCompositeOperation = "destination-in";
        shapePath(ctx, width, height, options.shape);
        ctx.fillStyle = "#000";
        ctx.fill();
        ctx.globalCompositeOperation = "source-over";
    }
    return out;
}

function stickerSize() {
    const longest = Math.max(editor.sel.w, editor.sel.h);
    const scale = Math.min(1, 768 / longest);
    return [Math.max(1, Math.round(editor.sel.w * scale)), Math.max(1, Math.round(editor.sel.h * scale))];
}

function renderPreview() {
    const preview = editor.preview;
    if (!preview) return;
    const [w, h] = editor.options.aspect > 0 ? [160, 160] : stickerSize();
    const scale = Math.min(1, 220 / Math.max(w, h));
    const out = renderCrop(Math.max(1, Math.round(w * scale)), Math.max(1, Math.round(h * scale)));
    preview.width = out.width;
    preview.height = out.height;
    const ctx = preview.getContext("2d");
    ctx.clearRect(0, 0, out.width, out.height);
    ctx.drawImage(out, 0, 0);
}

function hit(point) {
    const { sel, canvas, img } = editor;
    const k = img.naturalWidth / canvas.width;
    const grab = HANDLE * k;
    const corners = [
        { name: "nw", x: sel.x, y: sel.y, ax: sel.x + sel.w, ay: sel.y + sel.h },
        { name: "ne", x: sel.x + sel.w, y: sel.y, ax: sel.x, ay: sel.y + sel.h },
        { name: "sw", x: sel.x, y: sel.y + sel.h, ax: sel.x + sel.w, ay: sel.y },
        { name: "se", x: sel.x + sel.w, y: sel.y + sel.h, ax: sel.x, ay: sel.y },
    ];
    for (const c of corners) {
        if (Math.abs(point.x - c.x) <= grab && Math.abs(point.y - c.y) <= grab) return { mode: "resize", anchor: { x: c.ax, y: c.ay } };
    }
    if (point.x >= sel.x && point.x <= sel.x + sel.w && point.y >= sel.y && point.y <= sel.y + sel.h) {
        return { mode: "move", dx: point.x - sel.x, dy: point.y - sel.y };
    }
    return { mode: "new", anchor: point };
}

function rectFromAnchor(anchor, point) {
    const { img, options } = editor;
    let w = Math.abs(point.x - anchor.x);
    let h = Math.abs(point.y - anchor.y);
    if (options.aspect > 0) {
        h = w / options.aspect;
        if (anchor.y + (point.y >= anchor.y ? h : -h) > img.naturalHeight || anchor.y + (point.y >= anchor.y ? h : -h) < 0) {
            h = point.y >= anchor.y ? img.naturalHeight - anchor.y : anchor.y;
            w = h * options.aspect;
        }
    }
    const x = point.x >= anchor.x ? anchor.x : anchor.x - w;
    const y = point.y >= anchor.y ? anchor.y : anchor.y - h;
    return fitSelection({ x, y, w, h }, options.aspect, img.naturalWidth, img.naturalHeight);
}

function onDown(e) {
    if (!editor) return;
    const point = toImagePoint(e);
    if (editor.picking) {
        pickColor(point);
        return;
    }
    editor.drag = hit(point);
    editor.canvas.setPointerCapture(e.pointerId);
    e.preventDefault();
}

function onMove(e) {
    if (!editor || !editor.drag) return;
    const point = toImagePoint(e);
    const drag = editor.drag;
    const { img, options } = editor;
    if (drag.mode === "move") {
        editor.sel = fitSelection({ ...editor.sel, x: point.x - drag.dx, y: point.y - drag.dy }, options.aspect, img.naturalWidth, img.naturalHeight);
    } else {
        editor.sel = rectFromAnchor(drag.anchor, point);
    }
    draw();
}

function onUp() { if (editor) editor.drag = null; }

function pickColor(point) {
    const probe = document.createElement("canvas");
    probe.width = 1; probe.height = 1;
    const ctx = probe.getContext("2d", { willReadFrequently: true });
    ctx.drawImage(editor.img, clamp(Math.floor(point.x), 0, editor.img.naturalWidth - 1), clamp(Math.floor(point.y), 0, editor.img.naturalHeight - 1), 1, 1, 0, 0, 1, 1);
    const [r, g, b] = ctx.getImageData(0, 0, 1, 1).data;
    const hex = "#" + [r, g, b].map(v => v.toString(16).padStart(2, "0")).join("");
    editor.picking = false;
    editor.canvas.style.cursor = "";
    editor.options.backgroundColor = hex;
    editor.options.clearBackground = true;
    draw();
    if (editor.dotnet) editor.dotnet.invokeMethodAsync("OnBackgroundPicked", hex);
}

export function dispose() {
    if (!editor) return;
    editor.canvas.removeEventListener("pointerdown", onDown);
    editor.canvas.removeEventListener("pointermove", onMove);
    editor.canvas.removeEventListener("pointerup", onUp);
    editor.canvas.removeEventListener("pointercancel", onUp);
    editor = null;
}

// Starts (or restarts) the editor on a picture. Returns its size, or throws if it can't be opened.
export async function open(canvas, preview, src, options, dotnet) {
    dispose();
    const img = await loadImage(src);
    if (!img.naturalWidth || !img.naturalHeight) throw new Error("That picture is empty.");
    const maxWidth = Math.max(240, canvas.parentElement?.clientWidth || 640);
    const scale = Math.min(1, maxWidth / img.naturalWidth, 480 / img.naturalHeight);
    canvas.width = Math.max(1, Math.round(img.naturalWidth * scale));
    canvas.height = Math.max(1, Math.round(img.naturalHeight * scale));
    const start = defaultSelection(img.naturalWidth, img.naturalHeight, options.aspect);
    const inset = 0.8;
    const sel = fitSelection({
        x: start.x + start.w * (1 - inset) / 2, y: start.y + start.h * (1 - inset) / 2, w: start.w * inset, h: start.h * inset,
    }, options.aspect, img.naturalWidth, img.naturalHeight);
    editor = { canvas, preview, img, sel, options: { ...options }, dotnet, drag: null, picking: false };
    canvas.addEventListener("pointerdown", onDown);
    canvas.addEventListener("pointermove", onMove);
    canvas.addEventListener("pointerup", onUp);
    canvas.addEventListener("pointercancel", onUp);
    draw();
    return { width: img.naturalWidth, height: img.naturalHeight };
}

export function setOptions(options) {
    if (!editor) return;
    const aspectChanged = editor.options.aspect !== options.aspect;
    editor.options = { ...options };
    if (aspectChanged) {
        editor.sel = fitSelection(editor.sel, options.aspect, editor.img.naturalWidth, editor.img.naturalHeight);
    }
    draw();
}

export function startPickingColor() {
    if (!editor) return;
    editor.picking = true;
    editor.canvas.style.cursor = "crosshair";
}

// Returns the picture as a PNG (base64, no prefix). size > 0 makes a square emote of that many pixels.
export function exportPng(size) {
    if (!editor) return null;
    const [w, h] = size > 0 ? [size, size] : stickerSize();
    const out = renderCrop(w, h);
    return out.toDataURL("image/png").split(",")[1];
}
