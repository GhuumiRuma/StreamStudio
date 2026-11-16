import test from 'node:test';
import assert from 'node:assert/strict';
import { readFrame, framesSkipped, viewsOf, MAGIC, VERSION, HEADER_SIZE, SLOT_COUNT } from '../../../src/StreamStudio.App/wwwroot/js/engine-preview.js';

// Writes frames the way PreviewBufferWriter.cs does.
function newBuffer(capacityWidth, capacityHeight) {
  const slotSize = capacityWidth * capacityHeight * 4;
  const buffer = new ArrayBuffer(HEADER_SIZE + SLOT_COUNT * slotSize);
  const h = new Uint32Array(buffer, 0, HEADER_SIZE / 4);
  h[1] = VERSION;
  h[2] = capacityWidth;
  h[3] = capacityHeight;
  h[4] = capacityWidth * 4;
  h[5] = SLOT_COUNT;
  h[6] = HEADER_SIZE;
  h[7] = slotSize;
  h[9] = SLOT_COUNT - 1;
  h[0] = MAGIC;
  return { buffer, h, slotSize };
}

function writeFrame(target, width, height, fill, frameTime = 0) {
  const { buffer, h, slotSize } = target;
  const slot = (h[9] + 1) % SLOT_COUNT;
  const info = 12 + slot * 4;
  const start = h[info] | 1;
  h[info] = start;
  new Uint8Array(buffer, HEADER_SIZE + slot * slotSize, width * height * 4).fill(fill);
  h[info + 1] = width;
  h[info + 2] = height;
  h[info + 3] = width * 4;
  h[info] = start + 1;
  h[11] = frameTime;
  h[9] = slot;
  h[8] = h[8] + 1;
  return slot;
}

const imageOf = (width, height) => ({ width, height, data: new Uint8ClampedArray(width * height * 4) });

test('nothing to draw before the engine shares a picture', () => {
  assert.equal(readFrame(viewsOf(new ArrayBuffer(HEADER_SIZE + 3 * 64)), 0, imageOf).status, 'empty');
  const target = newBuffer(4, 4);
  assert.equal(readFrame(viewsOf(target.buffer), 0, imageOf).status, 'empty');
});

test('copies the newest picture and notices when nothing changed', () => {
  const target = newBuffer(8, 6);
  writeFrame(target, 4, 2, 7, 1234);
  writeFrame(target, 6, 4, 9, 5678);
  const views = viewsOf(target.buffer);

  const frame = readFrame(views, 0, imageOf);
  assert.equal(frame.status, 'frame');
  assert.equal(frame.sequence, 2);
  assert.equal(frame.width, 6);
  assert.equal(frame.height, 4);
  assert.equal(frame.frameTime, 5678);
  assert.equal(frame.retries, 0);
  assert.equal(frame.image.data.length, 6 * 4 * 4);
  assert.ok(frame.image.data.every(b => b === 9));

  assert.deepEqual(readFrame(views, 2, imageOf), { status: 'same', sequence: 2 });
});

test('throws away a copy that raced the engine and tries again', () => {
  const target = newBuffer(4, 4);
  writeFrame(target, 4, 4, 1);
  const views = viewsOf(target.buffer);
  let calls = 0;
  const frame = readFrame(views, 0, (w, hgt) => {
    calls++;
    if (calls === 1) {
      // The engine rewrote the same slot while the page was copying it.
      const info = 12 + target.h[9] * 4;
      target.h[info] += 2;
    }
    return imageOf(w, hgt);
  });
  assert.equal(frame.status, 'frame');
  assert.equal(frame.retries, 1);
  assert.equal(calls, 2);
});

test('gives up on a slot that is always being written', () => {
  const target = newBuffer(4, 4);
  const slot = writeFrame(target, 4, 4, 1);
  target.h[12 + slot * 4] |= 1;
  assert.equal(readFrame(viewsOf(target.buffer), 0, imageOf).status, 'torn');
});

test('refuses layouts it does not understand instead of drawing garbage', () => {
  const wrongStride = newBuffer(4, 4);
  const slot = writeFrame(wrongStride, 4, 4, 1);
  wrongStride.h[12 + slot * 4 + 3] = 20;
  assert.equal(readFrame(viewsOf(wrongStride.buffer), 0, imageOf).status, 'invalid');

  const tooBig = newBuffer(4, 4);
  const big = writeFrame(tooBig, 4, 4, 1);
  tooBig.h[12 + big * 4 + 1] = 8;
  assert.equal(readFrame(viewsOf(tooBig.buffer), 0, imageOf).status, 'invalid');

  const badSlot = newBuffer(4, 4);
  writeFrame(badSlot, 4, 4, 1);
  badSlot.h[9] = 7;
  assert.equal(readFrame(viewsOf(badSlot.buffer), 0, imageOf).status, 'invalid');

  const truncated = newBuffer(4, 4);
  writeFrame(truncated, 4, 4, 1);
  const short = truncated.buffer.slice(0, HEADER_SIZE + 64);
  assert.equal(readFrame(viewsOf(short), 0, imageOf).status, 'invalid');

  const newer = newBuffer(4, 4);
  writeFrame(newer, 4, 4, 1);
  newer.h[1] = VERSION + 1;
  assert.equal(readFrame(viewsOf(newer.buffer), 0, imageOf).status, 'empty');
});

test('counts pictures the page never drew, but not across an engine restart', () => {
  assert.equal(framesSkipped(0, 5), 0);
  assert.equal(framesSkipped(5, 6), 0);
  assert.equal(framesSkipped(5, 8), 2);
  assert.equal(framesSkipped(8, 2), 0);
  assert.equal(framesSkipped(1, 50000), 0);
});

test('how old pictures were when drawn is reported over the last 300 drawn', async () => {
  const listeners = {};
  const ticks = [];
  const realNow = Date.now;
  globalThis.chrome = { webview: { addEventListener: (type, fn) => { listeners[type] = fn; }, postMessage() { }, releaseBuffer() { } } };
  globalThis.requestAnimationFrame = fn => ticks.push(fn);
  globalThis.cancelAnimationFrame = () => { };
  globalThis.ImageData = class { constructor(width, height) { Object.assign(this, { width, height, data: new Uint8ClampedArray(width * height * 4) }); } };
  try {
    // A second copy of the page script, which finds the window's shared buffer when it loads.
    const preview = await import('../../../src/StreamStudio.App/wwwroot/js/engine-preview.js?latency');
    const target = newBuffer(4, 4);
    listeners.sharedbufferreceived({ additionalData: { kind: 'ss-preview' }, getBuffer: () => target.buffer });
    preview.attach({ width: 0, height: 0, classList: { add() { } }, getContext: () => ({ putImageData() { } }) });
    const now = 5_000_000;
    Date.now = () => now;
    const ages = Array.from({ length: 1000 }, (_, i) => (i < 700 ? 5000 + i : (i * 37) % 500));
    const percentiles = drawn => {
      const sorted = drawn.slice(-300).sort((a, b) => a - b);
      return { median: sorted[Math.floor(sorted.length / 2)], p95: sorted[Math.floor(sorted.length * 0.95)] };
    };
    ages.forEach((age, i) => {
      writeFrame(target, 4, 4, 1, now - age);
      ticks.shift()(i + 1);
      if (i === 9) { assert.deepEqual({ ...preview.stats().latencyMs }, percentiles(ages.slice(0, 10))); }
    });
    const stats = preview.stats();
    assert.equal(stats.drawn, 1000);
    assert.deepEqual({ ...stats.latencyMs }, percentiles(ages));
  } finally {
    Date.now = realNow;
    delete globalThis.chrome;
    delete globalThis.requestAnimationFrame;
    delete globalThis.cancelAnimationFrame;
    delete globalThis.ImageData;
  }
});
