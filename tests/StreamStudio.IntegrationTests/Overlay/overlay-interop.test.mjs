import test from 'node:test';
import assert from 'node:assert/strict';
import { createPreview, handleMessage, setOptions, destroyPreview } from '../../../src/StreamStudio.Overlay/wwwroot/overlay-interop.js';

// The app's overlay previews (StagePreview.razor) go through overlay-interop.js; the renderer itself is faked here.
const made = [];
globalThis.window = {
  StreamStudioOverlay: {
    create(root, options) {
      const preview = {
        root,
        options,
        messages: [],
        destroyed: false,
        handleMessage(message) { this.messages.push(message); },
        setOptions(next) { this.options = next; },
        destroy() { this.destroyed = true; }
      };
      made.push(preview);
      return preview;
    }
  }
};

test('a preview whose page was left before it started is skipped without an error', () => {
  for (const gone of [null, undefined]) {
    assert.equal(createPreview(gone, { showSafeZone: true }), 0);
  }

  assert.equal(made.length, 0);
  handleMessage(0, '{"type":"state"}');
  setOptions(0, { showSafeZone: false });
  destroyPreview(0);
  assert.equal(made.length, 0);
});

test('a preview on the page starts, gets messages and goes away', () => {
  const root = {};
  const id = createPreview(root, { showSafeZone: true });
  assert.ok(id > 0);
  const preview = made.at(-1);
  assert.equal(preview.root, root);
  assert.deepEqual(preview.options, { showSafeZone: true });

  handleMessage(id, 'first');
  setOptions(id, { showSafeZone: false });
  assert.deepEqual(preview.messages, ['first']);
  assert.deepEqual(preview.options, { showSafeZone: false });

  destroyPreview(id);
  assert.equal(preview.destroyed, true);
  handleMessage(id, 'late');
  assert.deepEqual(preview.messages, ['first']);
  assert.notEqual(createPreview({}, {}), id);
});

test('a preview-only state replaces public overlay state without changing other messages', () => {
  const id = createPreview({}, {});
  const preview = made.at(-1);
  const publicState = '{"type":"state","state":{"texts":[{"text":"old"}]},"scene":"Main"}';
  const privateState = '{"texts":[{"text":"draft"}]}';

  handleMessage(id, publicState, privateState);
  handleMessage(id, '{"type":"chat","message":{"text":"hello"}}', privateState);

  assert.deepEqual(preview.messages, [
    { type: 'state', state: { texts: [{ text: 'draft' }] }, scene: 'Main' },
    { type: 'chat', message: { text: 'hello' } }
  ]);
  assert.equal(publicState, '{"type":"state","state":{"texts":[{"text":"old"}]},"scene":"Main"}');
  destroyPreview(id);
});
