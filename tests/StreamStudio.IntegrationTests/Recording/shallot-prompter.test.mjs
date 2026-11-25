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

test('attaching a new story resets and stops the previous playback', async () => {
  const originalInterval = globalThis.setInterval;
  const originalClear = globalThis.clearInterval;
  const ticks = [];
  const cleared = [];
  globalThis.setInterval = callback => {
    ticks.push(callback);
    return ticks.length;
  };
  globalThis.clearInterval = timer => {
    cleared.push(timer);
  };

  const viewport = {
    scrollTop: 0,
    scrollHeight: 1000,
    clientHeight: 200,
  };
  try {
    attach(viewport, 80);
    play(viewport);
    const oldTick = ticks[0];
    oldTick();
    await new Promise(resolve => setTimeout(resolve, 20));
    oldTick();
    assert.ok(viewport.scrollTop > 0);

    attach(viewport, 20);
    assert.equal(viewport.scrollTop, 0);
    assert.deepEqual(cleared, [1]);

    await new Promise(resolve => setTimeout(resolve, 20));
    oldTick();
    assert.equal(viewport.scrollTop, 0);
  } finally {
    detach(viewport);
    globalThis.setInterval = originalInterval;
    globalThis.clearInterval = originalClear;
  }
});
