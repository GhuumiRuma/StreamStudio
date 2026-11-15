// Draws the built-in video engine's live picture on canvases, straight from the memory the engine writes it into
// (a WebView2 shared buffer the window hands over). The layout is PreviewBufferLayout.cs: a 256-byte header of
// little-endian uint32s, then three slots of tightly packed RGBA pixels. Each slot has its own sequence number that
// is odd while the engine writes it, so a copy that raced the engine is noticed and thrown away.
// The page only ever reads this memory: it's shared read-only, and writing to it would crash the page.

export const MAGIC = 0x56505353;
export const VERSION = 1;
export const HEADER_SIZE = 256;
export const SLOT_COUNT = 3;

const MAGIC_WORD = 0;
const VERSION_WORD = 1;
const CAPACITY_WIDTH_WORD = 2;
const CAPACITY_HEIGHT_WORD = 3;
const SLOT_SIZE_WORD = 7;
const FRAME_SEQUENCE_WORD = 8;
const LATEST_SLOT_WORD = 9;
const FLAGS_WORD = 10;
const FRAME_TIME_WORD = 11;
const SLOT_INFO_WORD = 12;
const SLOT_INFO_WORDS = 4;
const FLAG_ACTIVE = 1;
const STATS_INTERVAL_MS = 30000;
const LATENCY_SAMPLES = 300;

/** Views over one shared buffer: the header as uint32s and every byte. */
export function viewsOf(buffer) {
  return { header: new Uint32Array(buffer, 0, HEADER_SIZE / 4), bytes: new Uint8ClampedArray(buffer), byteLength: buffer.byteLength };
}

/**
 * Copies the newest complete picture into an ImageData-like target from getTarget(width, height).
 * Returns { status: 'empty' | 'same' | 'invalid' | 'torn' } or { status: 'frame', sequence, width, height, frameTime,
 * image, retries }. 'same' means nothing new since lastSequence.
 */
export function readFrame(views, lastSequence, getTarget) {
  const h = views.header;
  if (h[MAGIC_WORD] !== MAGIC || h[VERSION_WORD] !== VERSION) {
    return { status: 'empty' };
  }

  const capacityWidth = h[CAPACITY_WIDTH_WORD];
  const capacityHeight = h[CAPACITY_HEIGHT_WORD];
  const slotSize = capacityWidth * capacityHeight * 4;
  if (slotSize <= 0 || h[SLOT_SIZE_WORD] !== slotSize || HEADER_SIZE + SLOT_COUNT * slotSize > views.byteLength) {
    return { status: 'invalid' };
  }

  for (let attempt = 0; attempt < 3; attempt++) {
    const sequence = h[FRAME_SEQUENCE_WORD];
    if (sequence === 0) {
      return { status: 'empty' };
    }

    if (sequence === lastSequence) {
      return { status: 'same', sequence };
    }

    const slot = h[LATEST_SLOT_WORD];
    if (slot >= SLOT_COUNT) {
      return { status: 'invalid' };
    }

    const info = SLOT_INFO_WORD + slot * SLOT_INFO_WORDS;
    const before = h[info];
    if ((before & 1) !== 0) {
      continue;
    }

    const width = h[info + 1];
    const height = h[info + 2];
    const stride = h[info + 3];
    if (width === 0 || height === 0 || width > capacityWidth || height > capacityHeight || stride !== width * 4) {
      return { status: 'invalid' };
    }

    const start = HEADER_SIZE + slot * slotSize;
    const image = getTarget(width, height);
    image.data.set(views.bytes.subarray(start, start + stride * height));
    if (h[info] === before) {
      return { status: 'frame', sequence, width, height, frameTime: h[FRAME_TIME_WORD], image, retries: attempt };
    }
  }

  return { status: 'torn' };
}

/** Pictures the engine published that the page never drew, between two drawn ones (0 after an engine restart). */
export function framesSkipped(previous, next) {
  if (previous === 0 || next <= previous) {
    return 0;
  }

  const gap = next - previous - 1;
  return gap > 1000 ? 0 : gap;
}

function webview() {
  return globalThis.chrome ? globalThis.chrome.webview : undefined;
}

const state = {
  views: null,
  buffer: null,
  canvases: new Map(),
  raf: 0,
  lastSequence: 0,
  image: null,
  asked: false,
  stats: newStats(),
  lastReport: 0,
};

function newStats() {
  // latencies: the ages of the last LATENCY_SAMPLES pictures drawn, as a ring (latencyNext is overwritten next).
  return { since: performance.now(), drawn: 0, skipped: 0, torn: 0, retries: 0, latencies: new Uint32Array(LATENCY_SAMPLES), latencyCount: 0, latencyNext: 0 };
}

function onSharedBuffer(event) {
  const data = event.additionalData;
  if (!data || data.kind !== 'ss-preview') {
    return;
  }

  const buffer = event.getBuffer();
  if (state.buffer && state.buffer !== buffer) {
    try { webview().releaseBuffer(state.buffer); } catch { }
  }

  state.buffer = buffer;
  state.views = viewsOf(buffer);
  state.lastSequence = 0;
  schedule();
}

if (webview()) {
  webview().addEventListener('sharedbufferreceived', onSharedBuffer);
}

function image(width, height) {
  if (!state.image || state.image.width !== width || state.image.height !== height) {
    state.image = new ImageData(width, height);
  }

  return state.image;
}

function schedule() {
  if (!state.raf && state.views && state.canvases.size > 0) {
    state.raf = requestAnimationFrame(tick);
  }
}

function tick(now) {
  state.raf = 0;
  if (!state.views || state.canvases.size === 0) {
    return;
  }

  const result = readFrame(state.views, state.lastSequence, image);
  if (result.status === 'frame') {
    const stats = state.stats;
    stats.skipped += framesSkipped(state.lastSequence, result.sequence);
    stats.retries += result.retries;
    stats.drawn++;
    const latency = ((Date.now() >>> 0) - result.frameTime) >>> 0;
    if (latency < 10000) {
      stats.latencies[stats.latencyNext] = latency;
      stats.latencyNext = (stats.latencyNext + 1) % LATENCY_SAMPLES;
      stats.latencyCount = Math.min(LATENCY_SAMPLES, stats.latencyCount + 1);
    }

    state.lastSequence = result.sequence;
    for (const [canvas, entry] of state.canvases) {
      if (canvas.width !== result.width || canvas.height !== result.height) {
        canvas.width = result.width;
        canvas.height = result.height;
      }

      entry.context.putImageData(result.image, 0, 0);
      if (!entry.shown) {
        entry.shown = true;
        canvas.classList.add('has-frame');
      }
    }
  } else if (result.status === 'torn') {
    state.stats.torn++;
  }

  if (now - state.lastReport >= STATS_INTERVAL_MS && state.stats.drawn > 0) {
    state.lastReport = now;
    report();
  }

  schedule();
}

/** What the page drew lately: pictures per second, skipped and torn pictures, and how old pictures were when drawn. */
export function stats() {
  const s = state.stats;
  const seconds = Math.max(0.001, (performance.now() - s.since) / 1000);
  const sorted = s.latencies.slice(0, s.latencyCount).sort();
  const pick = q => sorted.length === 0 ? null : sorted[Math.min(sorted.length - 1, Math.floor(q * sorted.length))];
  return {
    fps: Math.round((s.drawn / seconds) * 10) / 10,
    drawn: s.drawn,
    skipped: s.skipped,
    torn: s.torn,
    retries: s.retries,
    latencyMs: { median: pick(0.5), p95: pick(0.95) },
    width: state.image ? state.image.width : 0,
    height: state.image ? state.image.height : 0,
    active: !!state.views && (state.views.header[FLAGS_WORD] & FLAG_ACTIVE) !== 0,
    seconds: Math.round(seconds),
  };
}

function report() {
  try { webview().postMessage('ss-preview:stats:' + JSON.stringify(stats())); } catch { }
  state.stats = newStats();
}

globalThis.__ssPreviewStats = stats;

/** Draws the live picture on this canvas until detach. */
export function attach(canvas) {
  if (!canvas || state.canvases.has(canvas)) {
    return;
  }

  state.canvases.set(canvas, { context: canvas.getContext('2d', { alpha: false }), shown: false });
  if (!state.views && !state.asked && webview()) {
    state.asked = true;
    webview().postMessage('ss-preview:ready');
  }

  // A canvas that joins later gets the current picture straight away.
  state.lastSequence = 0;
  schedule();
}

export function detach(canvas) {
  state.canvases.delete(canvas);
  if (state.canvases.size === 0 && state.raf) {
    cancelAnimationFrame(state.raf);
    state.raf = 0;
  }
}
