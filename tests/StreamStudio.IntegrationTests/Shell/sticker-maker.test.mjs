import test from 'node:test';
import assert from 'node:assert/strict';
import { dispose, open } from '../../../src/StreamStudio.App/wwwroot/js/sticker-maker.js';

test('a picture that loads after the page let the editor go starts nothing, but open still says what it was', async () => {
  const pictures = [];
  globalThis.Image = class { constructor() { pictures.push(this); } };
  const listening = [];
  const canvas = { width: 300, height: 150, addEventListener: type => listening.push(type) };
  try {
    const opening = open(canvas, {}, 'data:image/png;base64,AAAA', { aspect: 0 }, null);
    dispose();
    Object.assign(pictures[0], { naturalWidth: 64, naturalHeight: 32 }).onload();

    assert.deepEqual(await opening, { width: 64, height: 32, frames: 1 });
    assert.deepEqual(listening, []);
    assert.deepEqual([canvas.width, canvas.height], [300, 150], 'the canvas is left alone');
  } finally {
    delete globalThis.Image;
  }
});
