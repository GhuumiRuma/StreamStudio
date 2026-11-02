import test from 'node:test';
import assert from 'node:assert/strict';
import { resizeBox, rotateBox, snapBox, keepVisible, attach, detach, setItems } from '../../../src/StreamStudio.App/wwwroot/js/stage-editor.js';

test('an editor whose page was left before it started is skipped without an error', () => {
  assert.equal(attach(null, {}), 0);
  assert.equal(attach(undefined, {}), 0);
  detach(0);
  setItems(0, [], {});
});

test('resize uses rotated local axes and keeps opposite edge fixed', () => {
  const box = resizeBox({ x: 100, y: 100, width: 100, height: 50, rotation: 90, z: 0 }, 'e', 0, 20, false);
  assert.equal(Math.round(box.width), 120);
  assert.equal(Math.round(box.height), 50);
  assert.equal(Math.round(box.x), 90);
  assert.equal(Math.round(box.y), 110);
});

test('rotation snaps to fifteen degrees', () => {
  assert.equal(rotateBox({ x: 0, y: 0, width: 100, height: 100, rotation: 0, z: 0 }, 22, true).rotation, 15);
});

test('snap aligns item center to stage center', () => {
  const result = snapBox({ x: 908, y: 100, width: 100, height: 100, rotation: 0, z: 0 }, [], { showSafeZone: false }, 1, false);
  assert.equal(result.box.x, 910);
  assert.deepEqual(result.guides[0], { vertical: true, position: 960 });
});

test('keep visible leaves forty stage pixels on screen', () => {
  const box = keepVisible({ x: -500, y: 1200, width: 200, height: 100, rotation: 0, z: 0 });
  assert.equal(box.x, -160);
  assert.equal(box.y, 1040);
});
