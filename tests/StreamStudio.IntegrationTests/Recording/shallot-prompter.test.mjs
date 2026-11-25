import test from 'node:test';
import assert from 'node:assert/strict';
import { attach, detach, pause, play, reset, setSpeed } from '../../../src/StreamStudio.App/wwwroot/js/shallot-prompter.js';

test('teleprompter scrolls at its chosen speed, pauses, and resets', async () => {
  const originalInterval = globalThis.setInterval;
  const originalClear = globalThis.clearInterval;
  let tick = null;
  let cleared = 0;
  globalThis.setInterval = callback => {
    tick = callback;
    return 7;
  };
  globalThis.clearInterval = () => {
    cleared++;
  };

  try {
    const viewport = {
      scrollTop: 0,
      scrollHeight: 1000,
      clientHeight: 200,
    };
    attach(viewport, 80);
    play(viewport);
    assert.equal(typeof tick, 'function');
    tick();
    await new Promise(resolve => setTimeout(resolve, 20));
    tick();
    assert.ok(viewport.scrollTop > 0);

    setSpeed(viewport, 20);
    pause(viewport);
    const stoppedAt = viewport.scrollTop;
    tick();
    assert.equal(viewport.scrollTop, stoppedAt);

    reset(viewport);
    assert.equal(viewport.scrollTop, 0);
    detach(viewport);
    assert.ok(cleared >= 3);
  } finally {
    globalThis.setInterval = originalInterval;
    globalThis.clearInterval = originalClear;
  }
});
