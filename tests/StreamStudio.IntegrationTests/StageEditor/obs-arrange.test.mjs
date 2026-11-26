import test from 'node:test';
import assert from 'node:assert/strict';
import { attach, bounds, contains, cropBox, detach, getMetrics, guideLines, keepVisible, resize, snapMove, snapResize, unionBounds } from '../../../src/StreamStudio.App/wwwroot/js/obs-arrange.js';
import { position } from '../../../src/StreamStudio.App/wwwroot/js/popover-menu.js';

const canvas = { canvasWidth: 1920, canvasHeight: 1080 };
const round = box => Object.fromEntries(Object.entries(box).map(([k, v]) => [k, typeof v === 'number' ? Math.round(v * 100) / 100 : v]));
const box = (x, y, width, height, rotation = 0) => ({ x, y, width, height, rotation });

test('the outline around several things covers turned ones by their corners', () => {
  const u = round(unionBounds([box(0, 0, 100, 50), box(200, 100, 100, 100, 45)]));
  assert.deepEqual(u, { left: 0, top: 0, right: 320.71, bottom: 220.71 });
  assert.deepEqual(unionBounds([]), { left: 0, top: 0, right: 0, bottom: 0 });
  assert.deepEqual(round(bounds(box(0, 0, 100, 20, 90))), { left: 40, top: -40, right: 60, bottom: 60 });
});

test('a turned thing is only hit inside its turned box', () => {
  const turned = box(0, 0, 100, 20, 90);
  assert.equal(contains(turned, { x: 50, y: 50 }), true);
  assert.equal(contains(turned, { x: 90, y: 10 }), false);
});

test('a group snaps by the edge of its outline and shows one guide', () => {
  const moved = snapMove(canvas, [], [box(5, 300, 100, 100), box(200, 330, 100, 100)], [], 8);
  assert.equal(moved.dx, -5);
  assert.equal(moved.dy, 0);
  assert.deepEqual(moved.guides, [{ vertical: true, position: 0 }]);
});

test('moving things snap to other things but not to where they started, or to see-through overlays', () => {
  const items = [
    { id: 1, box: box(500, 500, 100, 100) },
    { id: 2, box: box(605, 200, 50, 50) },
    { id: 3, box: box(601, 0, 1319, 1080), passThrough: true },
  ];
  const moved = snapMove(canvas, items, [box(603, 200, 50, 50)], [2], 8);
  assert.equal(moved.dx, -3);
  assert.deepEqual(moved.guides, [{ vertical: true, position: 600 }]);
  assert.equal(snapMove(canvas, items, [box(603, 200, 50, 50)], [], 8).dx, 2);
});

test('the TikTok area adds its edges and middle to the snap lines', () => {
  const lines = guideLines({ ...canvas, safeZone: { x: 656, width: 608 } }, [], []);
  assert.ok([656, 960, 1264].every(x => lines.x.includes(x)));
  assert.deepEqual(lines.y, [0, 540, 1080]);
});

test('a drag can snap to lines worked out once for the whole drag', () => {
  const items = [{ id: 1, box: box(500, 500, 100, 100) }, { id: 2, box: box(605, 200, 50, 50) }];
  const lines = guideLines(canvas, items, [2]);
  const moving = [box(603, 200, 50, 50)];
  assert.deepEqual(snapMove(canvas, items, moving, [2], 8, lines), snapMove(canvas, items, moving, [2], 8));
  assert.deepEqual(snapResize(canvas, items, box(100, 100, 400, 200), 'se', 455, 236, false, [2], 8, lines),
    snapResize(canvas, items, box(100, 100, 400, 200), 'se', 455, 236, false, [2], 8));

  assert.equal(snapMove(canvas, items, moving, [2], 8, { x: [610], y: [] }).dx, 7, 'the given lines are the ones used');
  assert.deepEqual(snapResize(canvas, [], box(100, 100, 400, 200), 'se', 500, 0, false, [], 8, { x: [1003], y: [] }).guides, [{ vertical: true, position: 1003 }]);
});

test('resizing snaps each moving edge when the shape is free', () => {
  const sized = snapResize(canvas, [], box(100, 100, 400, 200), 'se', 455, 236, false, [], 8);
  assert.deepEqual(round(sized.box), box(100, 100, 860, 440));
  assert.deepEqual(sized.guides, [{ vertical: true, position: 960 }, { vertical: false, position: 540 }]);
});

test('resizing a picture that keeps its shape snaps only the closer edge', () => {
  const sized = snapResize(canvas, [], box(0, 0, 320, 180), 'se', 637, 357, true, [], 8);
  assert.deepEqual(round(sized.box), box(0, 0, 960, 540));
  assert.deepEqual(sized.guides, [{ vertical: false, position: 540 }]);

  const far = snapResize(canvas, [], box(100, 100, 400, 200), 'se', 455, 236, true, [], 8);
  assert.deepEqual(round(far.box), box(100, 100, 880, 440));
  assert.deepEqual(far.guides, [{ vertical: false, position: 540 }]);
});

test('turned things resize without snapping', () => {
  const sized = snapResize(canvas, [], box(100, 100, 400, 200, 30), 'se', 455, 236, false, [], 8);
  assert.deepEqual(sized.guides, []);
  assert.deepEqual(round(sized.box), round(resize(box(100, 100, 400, 200, 30), 'se', 455, 236, false)));
});

test('a corner keeps the shape, a turned edge keeps the far side still, and nothing gets smaller than 8 px', () => {
  assert.deepEqual(round(resize(box(0, 0, 160, 90), 'se', 160, 0, true)), box(0, 0, 320, 180));
  assert.deepEqual(round(resize(box(100, 100, 100, 50, 90), 'e', 0, 20, false)), box(90, 110, 120, 50, 90));
  assert.equal(resize(box(100, 100, 100, 50), 'e', -1000, 0, false).width, 8);
  const tiny = resize(box(0, 0, 160, 90), 'se', -1000, -1000, true);
  assert.ok(tiny.width >= 8 && tiny.height >= 8);
  assert.equal(Math.round(tiny.width / tiny.height * 100), Math.round(160 / 90 * 100));
});

test('cropping trims from the dragged side, never past 8 px or past what was trimmed before', () => {
  const room = { left: 0, top: 0, right: 50, bottom: 20 };
  const start = box(100, 100, 200, 100);

  const trimmedAll = cropBox(start, 'e', -500, 0, room);
  assert.equal(trimmedAll.widthChange, -192);
  assert.deepEqual(round(trimmedAll.box), box(100, 100, 8, 100));

  const opened = cropBox(start, 'e', 80, 0, room);
  assert.equal(opened.widthChange, 50);
  assert.deepEqual(round(opened.box), box(100, 100, 250, 100));

  assert.equal(cropBox(start, 'w', -30, 0, room).widthChange, 0);

  const left = cropBox(start, 'w', 30, 0, room);
  assert.equal(left.widthChange, -30);
  assert.deepEqual(round(left.box), box(130, 100, 170, 100));

  const corner = cropBox(start, 'se', 0, 40, room);
  assert.equal(corner.heightChange, 20);
  assert.equal(corner.widthChange, 0);
  assert.equal(cropBox(start, 'se', 0, 40, null).heightChange, 0);
});

test('something dragged off the picture keeps a corner on it', () => {
  assert.deepEqual(keepVisible(canvas, box(-500, 100, 100, 100)), box(-68, 100, 100, 100));
  assert.deepEqual(keepVisible(canvas, box(1950, 1100, 100, 100)), box(1888, 1048, 100, 100));
  assert.deepEqual(keepVisible(canvas, box(10, 10, 100, 100)), box(10, 10, 100, 100));
});

test('a layer stops by its id, or by its root when it goes before attach has answered', () => {
  const listening = new Set();
  const layer = () => ({ addEventListener: (type, handler) => listening.add(handler), removeEventListener: (type, handler) => listening.delete(handler) });
  const byId = attach(layer(), null);
  const root = layer();
  const byRoot = attach(root, null);

  detach(root);
  assert.equal(getMetrics(byRoot), null);
  assert.notEqual(getMetrics(byId), null, 'only that layer stops');

  detach(byId);
  assert.equal(getMetrics(byId), null);
  assert.equal(listening.size, 0, 'nothing listens any more');
});

test('menus open beside the pointer or under their button, and stay inside the window', () => {
  const viewport = { width: 1024, height: 768 };
  assert.deepEqual(position({ left: 1000, top: 700, right: 1000, bottom: 700 }, { width: 200, height: 150 }, viewport, false), { left: 800, top: 550 });
  assert.deepEqual(position({ left: 100, top: 50, right: 140, bottom: 80 }, { width: 180, height: 120 }, viewport, true), { left: 100, top: 84 });
  assert.deepEqual(position({ left: 950, top: 50, right: 1000, bottom: 80 }, { width: 180, height: 120 }, viewport, true), { left: 820, top: 84 });
  assert.deepEqual(position({ left: 100, top: 700, right: 140, bottom: 730 }, { width: 180, height: 120 }, viewport, true), { left: 100, top: 576 });
  assert.deepEqual(position({ left: 500, top: 300, right: 500, bottom: 300 }, { width: 2000, height: 2000 }, viewport, false), { left: 8, top: 8 });
});
