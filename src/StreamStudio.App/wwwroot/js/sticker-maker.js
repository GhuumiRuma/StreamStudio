// The sticker and emote maker: crop a picture, optionally clear its background and shape it, then export PNGs.
// One editor per page. Everything stays on this PC; pictures never leave the app.

let editor = null;
// Goes up each time the page lets the editor go, so an open() still loading its picture then doesn't start one.
let disposals = 0;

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
        x: (e.clientX - rect.left) * (editor.w / rect.width),
        y: (e.clientY - rect.top) * (editor.h / rect.height),
    };
}

function draw() {
    if (!editor) return;
    const { canvas, img, sel } = editor;
    const ctx = canvas.getContext("2d");
    ctx.clearRect(0, 0, canvas.width, canvas.height);
    ctx.drawImage(img, 0, 0, canvas.width, canvas.height);
    const k = canvas.width / editor.w;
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

// Draws the crop at the output size, shrinking in halves first so small emotes stay sharp. The preview passes its own
// canvases, each only ever reused at the size it was made with (setting its size clears it back to how a new one starts).
function renderCrop(width, height, frame = editor.img, canvases = null) {
    const { sel, options } = editor;
    let source = frame;
    let sx = sel.x, sy = sel.y, sw = sel.w, sh = sel.h;
    for (let n = 0; sw / 2 > width * 1.5 && sh / 2 > height * 1.5; n++) {
        const step = canvasOf(canvases, "step" + n, Math.max(1, Math.round(sw / 2)), Math.max(1, Math.round(sh / 2)));
        const sctx = step.getContext("2d");
        sctx.imageSmoothingQuality = "high";
        sctx.drawImage(source, sx, sy, sw, sh, 0, 0, step.width, step.height);
        source = step; sx = 0; sy = 0; sw = step.width; sh = step.height;
    }
    const out = canvasOf(canvases, "out", width, height);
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

function canvasOf(canvases, key, width, height) {
    let canvas = canvases ? canvases[key] : null;
    if (!canvas || canvas.width !== width || canvas.height !== height) {
        canvas = document.createElement("canvas");
        if (canvases) canvases[key] = canvas;
    }
    canvas.width = width;
    canvas.height = height;
    return canvas;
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
    const out = renderCrop(Math.max(1, Math.round(w * scale)), Math.max(1, Math.round(h * scale)), editor.frames[editor.previewIndex % editor.frames.length].bitmap, editor.canvases);
    preview.width = out.width;
    preview.height = out.height;
    const ctx = preview.getContext("2d");
    ctx.clearRect(0, 0, out.width, out.height);
    ctx.drawImage(out, 0, 0);
}

function hit(point) {
    const { sel, canvas, img } = editor;
    const k = editor.w / canvas.width;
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
        if (anchor.y + (point.y >= anchor.y ? h : -h) > editor.h || anchor.y + (point.y >= anchor.y ? h : -h) < 0) {
            h = point.y >= anchor.y ? editor.h - anchor.y : anchor.y;
            w = h * options.aspect;
        }
    }
    const x = point.x >= anchor.x ? anchor.x : anchor.x - w;
    const y = point.y >= anchor.y ? anchor.y : anchor.y - h;
    return fitSelection({ x, y, w, h }, options.aspect, editor.w, editor.h);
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
        editor.sel = fitSelection({ ...editor.sel, x: point.x - drag.dx, y: point.y - drag.dy }, options.aspect, editor.w, editor.h);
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
    ctx.drawImage(editor.img, clamp(Math.floor(point.x), 0, editor.w - 1), clamp(Math.floor(point.y), 0, editor.h - 1), 1, 1, 0, 0, 1, 1);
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
    disposals++;
    stop();
}

function stop() {
    if (!editor) return;
    clearTimeout(editor.timer);
    editor.canvas.removeEventListener("pointerdown", onDown);
    editor.canvas.removeEventListener("pointermove", onMove);
    editor.canvas.removeEventListener("pointerup", onUp);
    editor.canvas.removeEventListener("pointercancel", onUp);
    editor = null;
}

const MAX_FRAMES = 150;

// Every frame of an animated GIF, already combined into full pictures. Falls back to the first frame only.
async function decodeFrames(src, img) {
    const still = [{ bitmap: img, delay: 100 }];
    if (!/^data:image\/gif/i.test(src) || typeof ImageDecoder === "undefined") return still;
    try {
        const data = await (await fetch(src)).arrayBuffer();
        const decoder = new ImageDecoder({ data, type: "image/gif" });
        await decoder.tracks.ready;
        const count = Math.min(decoder.tracks.selectedTrack.frameCount, MAX_FRAMES);
        if (count < 2) { decoder.close(); return still; }
        const frames = [];
        for (let i = 0; i < count; i++) {
            const { image } = await decoder.decode({ frameIndex: i });
            frames.push({ bitmap: await createImageBitmap(image), delay: Math.max(20, Math.round((image.duration || 100000) / 1000)) });
            image.close();
        }
        decoder.close();
        return frames;
    } catch {
        return still;
    }
}

function previewTick() {
    if (!editor) return;
    editor.previewIndex = (editor.previewIndex + 1) % editor.frames.length;
    renderPreview();
    editor.timer = setTimeout(previewTick, editor.frames[editor.previewIndex].delay);
}

// Starts (or restarts) the editor on a picture, unless the page lets it go while the picture loads. Returns the
// picture's size and frame count, or throws if it can't be opened.
export async function open(canvas, preview, src, options, dotnet) {
    stop();
    const disposalsBefore = disposals;
    const img = await loadImage(src);
    const w = img.naturalWidth, h = img.naturalHeight;
    if (!w || !h) throw new Error("That picture is empty.");
    const frames = await decodeFrames(src, img);
    const info = { width: w, height: h, frames: frames.length };
    if (disposals !== disposalsBefore) return info;
    const maxWidth = Math.max(240, canvas.parentElement?.clientWidth || 640);
    const scale = Math.min(1, maxWidth / w, 480 / h);
    canvas.width = Math.max(1, Math.round(w * scale));
    canvas.height = Math.max(1, Math.round(h * scale));
    const start = defaultSelection(w, h, options.aspect);
    const inset = 0.8;
    const sel = fitSelection({
        x: start.x + start.w * (1 - inset) / 2, y: start.y + start.h * (1 - inset) / 2, w: start.w * inset, h: start.h * inset,
    }, options.aspect, w, h);
    editor = { canvas, preview, img: frames[0].bitmap, frames, previewIndex: 0, timer: null, w, h, sel, options: { ...options }, dotnet, drag: null, picking: false, canvases: {} };
    canvas.addEventListener("pointerdown", onDown);
    canvas.addEventListener("pointermove", onMove);
    canvas.addEventListener("pointerup", onUp);
    canvas.addEventListener("pointercancel", onUp);
    draw();
    if (frames.length > 1) editor.timer = setTimeout(previewTick, frames[0].delay);
    return info;
}

export function setOptions(options) {
    if (!editor) return;
    const aspectChanged = editor.options.aspect !== options.aspect;
    editor.options = { ...options };
    if (aspectChanged) {
        editor.sel = fitSelection(editor.sel, options.aspect, editor.w, editor.h);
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

// ---- Animated GIF output ----

// One shared 255-colour palette (index 0 is "clear") picked from the most common colours in all frames.
function buildPalette(images) {
    const counts = new Uint32Array(32768);
    // Colours in the order they're first seen, so colours seen equally often keep that order after the sort.
    const seen = [];
    for (const image of images) {
        const d = image.data;
        for (let i = 0; i < d.length; i += 8) {
            if (d[i + 3] < 128) continue;
            const key = ((d[i] >> 3) << 10) | ((d[i + 1] >> 3) << 5) | (d[i + 2] >> 3);
            if (counts[key]++ === 0) seen.push(key);
        }
    }
    const top = seen.sort((a, b) => counts[b] - counts[a]).slice(0, 255);
    const palette = [[0, 0, 0]];
    for (const key of top) palette.push([((key >> 10) << 3) | 4, (((key >> 5) & 31) << 3) | 4, ((key & 31) << 3) | 4]);
    while (palette.length < 256) palette.push([0, 0, 0]);
    return palette;
}

// The palette index for every pixel. cache holds the index picked for each 15-bit colour (-1: none yet) and is shared
// by all frames; out is reused when it has the right size.
function indexFrame(image, palette, cache, out) {
    const d = image.data;
    if (!out || out.length !== d.length / 4) out = new Uint8Array(d.length / 4);
    const rgb = new Int32Array(768);
    for (let c = 0; c < 256; c++) { rgb[c * 3] = palette[c][0]; rgb[c * 3 + 1] = palette[c][1]; rgb[c * 3 + 2] = palette[c][2]; }
    for (let i = 0, p = 0; i < d.length; i += 4, p++) {
        if (d[i + 3] < 128) { out[p] = 0; continue; }
        const key = ((d[i] >> 3) << 10) | ((d[i + 1] >> 3) << 5) | (d[i + 2] >> 3);
        let index = cache[key];
        if (index < 0) {
            let best = 1, bestDistance = Infinity;
            for (let c = 1; c < 256; c++) {
                const dr = d[i] - rgb[c * 3], dg = d[i + 1] - rgb[c * 3 + 1], db = d[i + 2] - rgb[c * 3 + 2];
                const distance = dr * dr + dg * dg + db * db;
                if (distance < bestDistance) { bestDistance = distance; best = c; }
            }
            index = best;
            cache[key] = index;
        }
        out[p] = index;
    }
    return out;
}

// The GIF file as it's written: a byte array that doubles when it's full.
class ByteWriter {
    constructor(capacity) {
        this.data = new Uint8Array(Math.max(256, capacity));
        this.length = 0;
    }

    reserve(count) {
        if (this.length + count <= this.data.length) return;
        let size = this.data.length * 2;
        while (size < this.length + count) size *= 2;
        const grown = new Uint8Array(size);
        grown.set(this.data.subarray(0, this.length));
        this.data = grown;
    }

    push(...values) {
        this.reserve(values.length);
        for (const value of values) this.data[this.length++] = value;
    }

    u16(value) { this.push(value & 255, (value >> 8) & 255); }

    ascii(text) { this.push(...[...text].map(c => c.charCodeAt(0))); }

    bytes() { return this.data.subarray(0, this.length); }
}

// Writes one frame's LZW codes straight into out as GIF data sub-blocks (a length byte, then up to 255 bytes).
// dictionary maps (prefix << 8) | index to its code (0: none); used lists what's in it, so it's emptied cheaply.
function lzw(indices, out, dictionary, used) {
    // At most one 12-bit code per index, plus the clear and end codes and a clear each time the dictionary fills.
    const most = Math.ceil((indices.length + 3 + indices.length / 3838) * 1.5) + 1;
    out.reserve(most + Math.ceil(most / 255) + 1);
    const bytes = out.data;
    let at = out.length, block = at++, filled = 0;
    let buffer = 0, bits = 0, entries = 0;
    const emit = byte => {
        if (filled === 255) { bytes[block] = 255; block = at++; filled = 0; }
        bytes[at++] = byte;
        filled++;
    };
    const write = (code, size) => {
        buffer |= code << bits;
        bits += size;
        while (bits >= 8) { emit(buffer & 255); buffer >>>= 8; bits -= 8; }
    };
    const forget = () => { while (entries > 0) dictionary[used[--entries]] = 0; };
    const clear = 256, end = 257;
    let size = 9, next = 258;
    write(clear, size);
    let prefix = indices[0];
    for (let i = 1; i < indices.length; i++) {
        const byte = indices[i];
        const key = (prefix << 8) | byte;
        const found = dictionary[key];
        if (found !== 0) { prefix = found; continue; }
        write(prefix, size);
        if (next < 4096) {
            dictionary[key] = next++;
            used[entries++] = key;
            if (next > (1 << size) && size < 12) size++;
        } else {
            write(clear, size);
            forget();
            size = 9; next = 258;
        }
        prefix = byte;
    }
    write(prefix, size);
    write(end, size);
    if (bits > 0) emit(buffer & 255);
    bytes[block] = filled;
    out.length = at;
    forget();
}

function encodeGif(width, height, images, delays, palette) {
    const out = new ByteWriter(1024 + width * height);
    out.ascii("GIF89a");
    out.u16(width); out.u16(height);
    out.push(0xF7, 0, 0);
    for (const [r, g, b] of palette) out.push(r, g, b);
    out.push(0x21, 0xFF, 11);
    out.ascii("NETSCAPE2.0");
    out.push(3, 1, 0, 0, 0);
    const cache = new Int16Array(32768).fill(-1);
    const dictionary = new Uint16Array(4096 << 8);
    const used = new Uint32Array(4096);
    let indices = null;
    images.forEach((image, n) => {
        const delay = Math.max(2, Math.round(delays[n] / 10));
        out.push(0x21, 0xF9, 4, 0x09, delay & 255, (delay >> 8) & 255, 0, 0);
        out.push(0x2C); out.u16(0); out.u16(0); out.u16(width); out.u16(height); out.push(0);
        out.push(8);
        indices = indexFrame(image, palette, cache, indices);
        lzw(indices, out, dictionary, used);
        out.push(0);
    });
    out.push(0x3B);
    return out.bytes();
}

// Whole 3-byte groups per piece, so the pieces join up into exactly what one btoa() of everything gives.
function toBase64(bytes) {
    let text = "";
    for (let i = 0; i < bytes.length; i += 0x7FFE) text += btoa(String.fromCharCode(...bytes.subarray(i, i + 0x7FFE)));
    return text;
}

// Returns the picture as an animated GIF (base64). size > 0 makes a square emote of that many pixels. Emotes keep
// at most 60 frames and 5 seconds, which is what Twitch allows.
export function exportGif(size) {
    if (!editor) return null;
    let [w, h] = size > 0 ? [size, size] : stickerSize();
    if (size <= 0) {
        const scale = Math.min(1, 480 / Math.max(w, h));
        w = Math.max(1, Math.round(w * scale)); h = Math.max(1, Math.round(h * scale));
    }
    let frames = editor.frames;
    if (size > 0 && frames.length > 60) {
        const kept = [];
        const step = frames.length / 60;
        for (let i = 0; i < 60; i++) {
            const from = Math.floor(i * step), to = Math.max(from + 1, Math.floor((i + 1) * step));
            kept.push({ bitmap: frames[from].bitmap, delay: frames.slice(from, to).reduce((s, f) => s + f.delay, 0) });
        }
        frames = kept;
    }
    let delays = frames.map(f => f.delay);
    if (size > 0) {
        const total = delays.reduce((s, d) => s + d, 0);
        if (total > 5000) delays = delays.map(d => d * 5000 / total);
    }
    const images = frames.map(f => {
        const canvas = renderCrop(w, h, f.bitmap);
        return canvas.getContext("2d").getImageData(0, 0, w, h);
    });
    return toBase64(encodeGif(w, h, images, delays, buildPalette(images)));
}
