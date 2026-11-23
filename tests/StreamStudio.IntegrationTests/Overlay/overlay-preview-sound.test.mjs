import test from 'node:test';
import assert from 'node:assert/strict';
import { playPreviewSound, stopPreviewSounds } from '../../../src/StreamStudio.Overlay/wwwroot/overlay-interop.js';

// The app's own sound preview (PreviewAudioPlayer.razor) plays through playPreviewSound; Audio is faked here.
const played = [];
globalThis.Audio = class {
  constructor(src) { this.src = src; this.volume = 1; this.paused = false; played.push(this); }
  play() { return Promise.resolve(); }
  pause() { this.paused = true; }
};

test('a sound plays from the preview address with its volume kept in range', () => {
  played.length = 0;
  playPreviewSound({ type: 'sound', mediaId: 'a b', volume: 5, playId: 'p1' }, 'http://x/m/');
  playPreviewSound(JSON.stringify({ type: 'sound', mediaId: 'c', volume: -1, playId: 'p2' }), 'http://x/m/');

  assert.equal(played[0].src, 'http://x/m/a%20b');
  assert.equal(played[0].volume, 1);
  assert.equal(played[1].volume, 0);
  stopPreviewSounds();
});

test('stop all and a skipped alert silence only what they should', () => {
  played.length = 0;
  playPreviewSound({ type: 'sound', mediaId: 'one', playId: 'a' }, '/m/');
  playPreviewSound({ type: 'sound', mediaId: 'two', playId: 'b' }, '/m/');
  playPreviewSound({ type: 'alertEnd', id: 'a', stopSound: true }, '/m/');
  assert.equal(played[0].paused, true);
  assert.equal(played[1].paused, false);

  playPreviewSound({ type: 'stopSounds' }, '/m/');
  assert.equal(played[1].paused, true);
});

test('messages that are not sounds are ignored', () => {
  played.length = 0;
  playPreviewSound({ type: 'sound' }, '/m/');
  playPreviewSound({ type: 'scene' }, '/m/');
  assert.equal(played.length, 0);
});
