import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

// The on-stream alert popup's checks (0.12.0), loaded the way the overlay page loads the script (no page needed).
const source = readFileSync(new URL('../../../src/StreamStudio.Overlay/wwwroot/overlay-renderer.js', import.meta.url), 'utf8');
const sandbox = { window: {} };
vm.runInNewContext(source, sandbox);
const { view, textMax, messageMax } = sandbox.window.StreamStudioOverlay.alerts;

const good = {
  type: 'alert',
  id: 'abc123def456',
  kind: 'cheer',
  text: 'Ann cheered 100 bits!',
  message: 'great stream',
  mediaId: 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.gif',
  mediaKind: 'image',
  box: { x: 40, y: 50, width: 600, height: 230, rotation: 0, z: 0 },
  durationMs: 6000
};

// Objects made inside the script's sandbox are copied out, so they compare as plain objects.
const plain = (shown) => (shown === null ? null : { ...shown, box: { ...shown.box } });

test('an alert from the app is drawn as it says', () => {
  assert.deepEqual(plain(view(good)), {
    id: 'abc123def456',
    kind: 'cheer',
    text: 'Ann cheered 100 bits!',
    message: 'great stream',
    mediaId: 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.gif',
    mediaKind: 'image',
    box: { x: 40, y: 50, width: 600, height: 230 },
    durationMs: 6000
  });
  assert.equal(view({ ...good, mediaKind: 'video', mediaId: 'cccccccccccccccccccccccccccccccc.webm' }).mediaKind, 'video');
});

test('an alert without a usable id is not drawn', () => {
  for (const id of [undefined, null, 42, '', 'has space', '<img src=x>', 'a'.repeat(65)]) {
    assert.equal(view({ ...good, id }), null, String(id));
  }
  assert.equal(view(null), null);
});

test('only a media file name from the app is used for the picture', () => {
  for (const mediaId of ['../secrets.dat', 'https://evil.example/x.png', 'x.png?y=1', 'a b.png', '', 42]) {
    const shown = view({ ...good, mediaId });
    assert.equal(shown.mediaId, null, String(mediaId));
    assert.equal(shown.mediaKind, null, String(mediaId));
  }
});

test('words are plain text cut to size, and an empty message shows nothing', () => {
  const long = view({ ...good, text: 'x'.repeat(500), message: 'y'.repeat(500) });
  assert.equal(long.text.length, textMax);
  assert.ok(long.text.endsWith('…'));
  assert.equal(long.message.length, messageMax);
  assert.equal(view({ ...good, text: { toString: () => 'sneaky' } }).text, '');
  assert.equal(view({ ...good, message: '' }).message, null);
  assert.equal(view({ ...good, message: undefined }).message, null);
  assert.equal(view({ ...good, kind: 'cheer<script>' }).kind, 'alert');
});

test('the popup stays on the stage and on screen for a sensible time', () => {
  assert.deepEqual(plain(view({ ...good, box: { x: -100, y: 5000, width: 600, height: 230 } })).box, { x: 0, y: 850, width: 600, height: 230 });
  assert.deepEqual(plain(view({ ...good, box: { x: 10, y: 10, width: 99999, height: 99999 } })).box, { x: 0, y: 0, width: 1920, height: 1080 });
  assert.deepEqual(plain(view({ ...good, box: { x: 'left', y: NaN, width: null } })).box, { x: 0, y: 0, width: 600, height: 230 });
  assert.deepEqual(plain(view({ ...good, box: undefined })).box, { x: 0, y: 0, width: 600, height: 230 });
  assert.equal(view({ ...good, durationMs: 10 }).durationMs, 1000);
  assert.equal(view({ ...good, durationMs: 999999 }).durationMs, 60000);
  assert.equal(view({ ...good, durationMs: 'soon' }).durationMs, 6000);
});
