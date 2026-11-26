// Moving, resizing and cropping things on the live picture, in canvas pixels.
// The layer covers the picture exactly, so canvas = layer size / scale. Boxes are upright rectangles turned around
// their centre (ObsLayoutMath.ObsBox). Dragging only redraws the boxes here; .NET hears at most every COMMIT_MS and
// once at the end, and sends one request at a time. Nothing runs against the page until attach(), so Node tests can
// import the helpers at the bottom.
const MIN_SIZE = 8;
const MIN_VISIBLE = 32;
const SNAP_SCREEN_PX = 8;
const COMMIT_MS = 120;
const DRAG_START_PX = 3;
const HOLD_MS = 1500;
const MAX_FRAMES = 600;
const ARROWS = ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'];
const CTRL_KEYS = ['a', 'f', 's', 'd', 'r', 'home', 'end', 'arrowup', 'arrowdown'];
const MODIFIERS = ['Shift', 'Control', 'Alt'];
const EVENTS = ['pointerdown', 'pointermove', 'pointerup', 'pointercancel', 'lostpointercapture', 'pointerleave', 'keydown', 'keyup', 'contextmenu'];
let nextId = 1;
const instances = new Map();

export function attach(root, dotNet) {
  const id = nextId++;
  const state = {
    id, root, dotNet,
    items: [],
    options: normalizeOptions(null),
    drag: null,
    held: new Map(),
    holdTimer: 0,
    raf: 0,
    commits: 0,
    hoverId: null,
    frames: [],
    lastFrame: 0,
    guideKey: '',
    keyboardMenuAt: -Infinity,
    // Elements found by querySelector, kept until setItems (Blazor may have replaced them) or until they're gone.
    elements: new Map(),
    parts: {},
  };
  state.handlers = {
    pointerdown: e => onPointerDown(state, e),
    pointermove: e => onPointerMove(state, e),
    pointerup: e => onPointerUp(state, e),
    pointercancel: e => onPointerUp(state, e),
    lostpointercapture: e => onPointerUp(state, e),
    pointerleave: () => { if (!state.drag) { setHover(state, null); } },
    keydown: e => onKeyDown(state, e),
    keyup: e => onKeyUp(state, e),
    contextmenu: e => onContextMenu(state, e),
  };
  EVENTS.forEach(type => root.addEventListener(type, state.handlers[type]));
  instances.set(id, state);
  return id;
}

/** Stops a layer, found by its root or by the id attach() returned (the root works even before attach() has answered). */
export function detach(idOrRoot) {
  const state = instances.get(idOrRoot) ?? [...instances.values()].find(s => s.root === idOrRoot);
  if (!state) { return; }
  EVENTS.forEach(type => state.root.removeEventListener(type, state.handlers[type]));
  if (state.raf) { cancelAnimationFrame(state.raf); }
  if (state.holdTimer) { clearTimeout(state.holdTimer); }
  instances.delete(state.id);
}

/**
 * Items top of the stack first: { id, box: {x, y, width, height, rotation}, editable, lockAspect, passThrough, cropRoom }.
 * options: { canvasWidth, canvasHeight, selectedIds, snap, safeZone: {x, width} | null, release }. release says .NET has
 * heard back about every move it sent, so the boxes it gives are the real places.
 */
export function setItems(id, items, options) {
  const state = instances.get(id);
  if (!state) { return; }
  state.items = (items || []).map(normalizeItem);
  state.options = normalizeOptions(options);
  state.elements.clear();
  state.parts = {};
  if (state.drag) { state.drag.lines = null; }
  const now = performance.now();
  for (const [heldId, held] of [...state.held]) {
    const item = find(state, heldId);
    if ((options && options.release) || !item || same(item.box, held.box) || now > held.until) { state.held.delete(heldId); }
  }

  const drag = state.drag;
  if (drag && drag.moved) {
    // Blazor may have redrawn a box: put the dragged ones back where the pointer has them.
    drag.boxes.forEach((box, i) => apply(state, drag.ids[i], box));
  }

  state.held.forEach((held, heldId) => apply(state, heldId, held.box));
  updateGroup(state);
  if (state.hoverId != null && !find(state, state.hoverId)) { setHover(state, null); }
}

/** For measuring: how often .NET was told about a drag, and how evenly the last drag's frames came. */
export function getMetrics(id) {
  const state = instances.get(id);
  if (!state) { return null; }
  const sorted = [...state.frames].sort((a, b) => a - b);
  const pick = q => (sorted.length ? sorted[Math.min(sorted.length - 1, Math.floor(q * sorted.length))] : 0);
  return {
    commits: state.commits,
    dragging: !!(state.drag && state.drag.moved),
    held: state.held.size,
    frames: { count: sorted.length, p50: pick(0.5), p95: pick(0.95), max: sorted.length ? sorted[sorted.length - 1] : 0 },
  };
}

function onPointerDown(state, e) {
  if (e.button !== 0 || state.drag || inPopover(e.target)) { return; }
  const pt = toCanvas(state, e.clientX, e.clientY);
  const selected = state.options.selectedIds;
  const single = selected.length === 1 ? find(state, selected[0]) : null;
  const handleEl = closest(e.target, '[data-handle]');
  if (handleEl && single && state.root.contains(handleEl)) {
    e.preventDefault();
    focusBox(state, single.id);
    const handle = handleEl.dataset.handle;
    if (!single.editable) { return; }
    if (!e.altKey) {
      begin(state, e, 'resize', [single], handle, pt, null);
    } else if (single.cropRoom) {
      begin(state, e, 'crop', [single], handle, pt, null);
    } else {
      call(state, 'CropUnavailableFromJs', single.id);
    }

    return;
  }

  const hits = hitList(state, pt);
  const toggle = e.ctrlKey || e.shiftKey || e.metaKey;
  if (hits.length === 0) {
    if (!toggle && selected.length > 0) { setSelection(state, []); }
    focusRoot(state);
    return;
  }

  e.preventDefault();
  setHover(state, null);
  const front = hits[0];
  if (toggle) {
    setSelection(state, selected.includes(front.id) ? selected.filter(i => i !== front.id) : [...selected, front.id]);
    focusBox(state, front.id);
    return;
  }

  // Pressing on something already picked drags all the picked things, even from behind something else. A click that
  // doesn't move picks just the thing in front.
  const pressed = hits.find(i => selected.includes(i.id));
  let ids = selected;
  let clickPicks = null;
  if (!pressed) {
    ids = [front.id];
    setSelection(state, ids);
  } else if (pressed.id !== front.id || selected.length > 1) {
    clickPicks = front.id;
  }

  const grabbed = pressed || front;
  focusBox(state, grabbed.id);
  const group = grabbed.editable ? ids.map(i => find(state, i)).filter(i => i && i.editable) : [];
  begin(state, e, 'move', group, null, pt, clickPicks);
}

function begin(state, e, mode, items, handle, pt, clickPicks) {
  try { state.root.setPointerCapture(e.pointerId); } catch { }
  const startBoxes = items.map(i => ({ ...currentBox(state, i.id) }));
  state.drag = {
    mode, handle, items, clickPicks,
    ids: items.map(i => i.id),
    pointerId: e.pointerId,
    start: pt,
    startClient: { x: e.clientX, y: e.clientY },
    startBoxes,
    boxes: startBoxes.map(b => ({ ...b })),
    crop: { widthChange: 0, heightChange: 0 },
    pointer: { x: e.clientX, y: e.clientY, ctrl: e.ctrlKey, alt: e.altKey, shift: e.shiftKey },
    guides: [],
    lines: null,
    moved: false,
    dirty: false,
    lastCommit: 0,
  };
}

function onPointerMove(state, e) {
  const drag = state.drag;
  if (!drag) {
    if (e.pointerType !== 'touch') { setHover(state, inPopover(e.target) ? null : hitList(state, toCanvas(state, e.clientX, e.clientY))[0] || null); }
    return;
  }

  if (e.pointerId !== drag.pointerId) { return; }
  e.preventDefault();
  drag.pointer = { x: e.clientX, y: e.clientY, ctrl: e.ctrlKey, alt: e.altKey, shift: e.shiftKey };
  if (!drag.moved) {
    if (drag.items.length === 0 || Math.hypot(e.clientX - drag.startClient.x, e.clientY - drag.startClient.y) < DRAG_START_PX) { return; }
    drag.moved = true;
    drag.ids.forEach(i => state.held.delete(i));
    state.root.classList.add('is-dragging');
    state.frames = [];
    state.lastFrame = 0;
    call(state, 'BeginDragFromJs', drag.ids, drag.mode);
  }

  recompute(state);
  schedule(state);
  const now = performance.now();
  if (now - drag.lastCommit >= COMMIT_MS) {
    drag.lastCommit = now;
    commit(state, drag, false);
  }
}

function onPointerUp(state, e) {
  const drag = state.drag;
  if (!drag || e.pointerId !== drag.pointerId) { return; }
  state.drag = null;
  try { state.root.releasePointerCapture(e.pointerId); } catch { }
  state.root.classList.remove('is-dragging');
  drawGuides(state, []);
  if (!drag.moved) {
    if (drag.clickPicks != null) { setSelection(state, [drag.clickPicks]); focusBox(state, drag.clickPicks); }
    return;
  }

  // Keep the boxes where she let go until .NET says the moves have landed.
  const until = performance.now() + HOLD_MS;
  drag.boxes.forEach((box, i) => {
    state.held.set(drag.ids[i], { box: { ...box }, until });
    apply(state, drag.ids[i], box);
  });
  updateGroup(state);
  commit(state, drag, true);
  expireHeldLater(state);
  focusBox(state, drag.ids[drag.ids.length - 1]);
}

/** Esc while dragging: everything goes back to where it started. */
function cancelDrag(state) {
  const drag = state.drag;
  state.drag = null;
  try { state.root.releasePointerCapture(drag.pointerId); } catch { }
  state.root.classList.remove('is-dragging');
  drawGuides(state, []);
  if (!drag.moved) { return; }
  drag.startBoxes.forEach((box, i) => apply(state, drag.ids[i], box));
  updateGroup(state);
  call(state, 'CancelDragFromJs');
}

function recompute(state) {
  const drag = state.drag;
  const p = drag.pointer;
  const rect = state.root.getBoundingClientRect();
  const pt = toCanvas(state, p.x, p.y, rect);
  const dx = pt.x - drag.start.x;
  const dy = pt.y - drag.start.y;
  // Ctrl (or Alt, as before) does the opposite of the "Snap into place" switch while it's held.
  const snapOn = state.options.snap !== (p.ctrl || p.alt);
  const threshold = SNAP_SCREEN_PX / Math.max(0.05, scale(state, rect));
  let guides = [];
  if (drag.mode === 'move') {
    let boxes = drag.startBoxes.map(b => ({ ...b, x: b.x + dx, y: b.y + dy }));
    if (snapOn) {
      const snapped = snapMove(state.options, state.items, boxes, drag.ids, threshold, snapLines(state, drag));
      boxes = shiftBoxes(boxes, snapped.dx, snapped.dy);
      guides = snapped.guides;
    }

    const visible = visibleShift(state.options, unionBounds(boxes));
    drag.boxes = shiftBoxes(boxes, visible.dx, visible.dy);
  } else if (drag.mode === 'resize') {
    // "Keep its shape" (lockAspect) decides; holding Shift does the opposite for this drag.
    const keepAspect = drag.items[0].lockAspect !== p.shift;
    let box;
    if (snapOn) {
      const snapped = snapResize(state.options, state.items, drag.startBoxes[0], drag.handle, dx, dy, keepAspect, drag.ids, threshold, snapLines(state, drag));
      box = snapped.box;
      guides = snapped.guides;
    } else {
      box = resize(drag.startBoxes[0], drag.handle, dx, dy, keepAspect);
    }

    drag.boxes = [keepVisible(state.options, box)];
  } else {
    const cropped = cropBox(drag.startBoxes[0], drag.handle, dx, dy, drag.items[0].cropRoom);
    drag.boxes = [cropped.box];
    drag.crop = { widthChange: cropped.widthChange, heightChange: cropped.heightChange };
  }

  drag.guides = guides;
  drag.dirty = true;
}

/** The lines a drag snaps to, worked out once per drag: only setItems (new items or options) changes them. */
function snapLines(state, drag) {
  if (!drag.lines) { drag.lines = guideLines(state.options, state.items, drag.ids); }
  return drag.lines;
}

function commit(state, drag, final) {
  state.commits++;
  if (drag.mode === 'crop') {
    call(state, 'CommitCropFromJs', drag.ids[0], drag.handle, drag.crop.widthChange, drag.crop.heightChange, !!final);
  } else {
    const boxes = drag.boxes.map((b, i) => ({ id: drag.ids[i], x: b.x, y: b.y, width: b.width, height: b.height, rotation: b.rotation }));
    call(state, 'CommitBoxesFromJs', boxes, !!final);
  }
}

function schedule(state) {
  if (!state.raf) { state.raf = requestAnimationFrame(now => frame(state, now)); }
}

function frame(state, now) {
  state.raf = 0;
  const drag = state.drag;
  if (!drag || !drag.moved) { return; }
  if (state.lastFrame) {
    state.frames.push(now - state.lastFrame);
    if (state.frames.length > MAX_FRAMES) { state.frames.shift(); }
  }

  state.lastFrame = now;
  // Every frame, not only after a move: a Blazor render in between may have put a dragged box back where it started.
  drag.boxes.forEach((box, i) => apply(state, drag.ids[i], box));
  if (drag.dirty) {
    drag.dirty = false;
    drawGuides(state, drag.guides);
    updateGroup(state);
  }

  schedule(state);
}

function expireHeldLater(state) {
  if (state.holdTimer) { clearTimeout(state.holdTimer); }
  state.holdTimer = setTimeout(() => {
    state.holdTimer = 0;
    const now = performance.now();
    for (const [heldId, held] of [...state.held]) {
      if (now < held.until) { continue; }
      // No word back in time (or it was refused): show the last place .NET knows about.
      state.held.delete(heldId);
      const item = find(state, heldId);
      if (item) { apply(state, heldId, item.box); }
    }

    if (state.held.size > 0) { expireHeldLater(state); }
    updateGroup(state);
  }, HOLD_MS + 50);
}

function onKeyDown(state, e) {
  if (inPopover(e.target)) { return; }
  const drag = state.drag;
  if (drag) {
    if (e.key === 'Escape') {
      cancelDrag(state);
    } else if (MODIFIERS.includes(e.key) && drag.moved) {
      drag.pointer = { ...drag.pointer, ctrl: e.ctrlKey, alt: e.altKey, shift: e.shiftKey };
      recompute(state);
      schedule(state);
    }

    e.preventDefault();
    return;
  }

  if (e.key === 'ContextMenu' || (e.key === 'F10' && e.shiftKey)) {
    e.preventDefault();
    openMenuFromKeyboard(state);
    return;
  }

  if (e.altKey || e.metaKey) { return; }
  const arrow = ARROWS.includes(e.key);
  const command = e.key === 'Escape' || (e.ctrlKey && !e.shiftKey && CTRL_KEYS.includes(e.key.toLowerCase()));
  if ((!arrow && !command) || (arrow && e.ctrlKey && e.shiftKey)) { return; }

  // Ctrl+R would reload the page and Ctrl+F would search it; the editor uses them like OBS does.
  e.preventDefault();
  const box = closest(e.target, '[data-item-id]');
  if (box && e.key !== 'Escape') {
    // A thing she moved to with Tab becomes the selected thing before the key acts on it (.NET selects it too).
    const id = Number(box.dataset.itemId);
    if (Number.isFinite(id) && !state.options.selectedIds.includes(id) && !(e.ctrlKey && e.key.toLowerCase() === 'a')) {
      state.options.selectedIds = [id];
      updateGroup(state);
    }
  }

  call(state, 'KeyFromJs', e.key, e.ctrlKey, e.shiftKey, state.options.selectedIds.slice());
}

function onKeyUp(state, e) {
  const drag = state.drag;
  if (!drag || !drag.moved || !MODIFIERS.includes(e.key)) { return; }
  e.preventDefault();
  drag.pointer = { ...drag.pointer, ctrl: e.ctrlKey, alt: e.altKey, shift: e.shiftKey };
  recompute(state);
  schedule(state);
}

function onContextMenu(state, e) {
  if (inPopover(e.target)) { return; }
  e.preventDefault();
  // Shift+F10 and the menu key already opened it from keydown.
  if (state.drag || performance.now() - state.keyboardMenuAt < 1000) { return; }
  const hits = hitList(state, toCanvas(state, e.clientX, e.clientY));
  const selected = state.options.selectedIds;
  let ids = [];
  if (hits.some(i => selected.includes(i.id))) {
    ids = selected.slice();
  } else if (hits.length > 0) {
    ids = [hits[0].id];
  }

  // .NET picks these itself before it opens the menu, so the menu always matches what's picked.
  state.options.selectedIds = ids;
  updateGroup(state);
  setHover(state, null);
  if (ids.length > 0) { focusBox(state, ids[ids.length - 1]); } else { focusRoot(state); }
  call(state, 'OpenMenuFromJs', e.clientX, e.clientY, ids, false);
}

function openMenuFromKeyboard(state) {
  state.keyboardMenuAt = performance.now();
  const ids = state.options.selectedIds.slice();
  const r = state.root.getBoundingClientRect();
  let x = r.left + r.width / 2;
  let y = r.top + r.height / 2;
  const primary = ids.length > 0 ? currentBox(state, ids[ids.length - 1]) : null;
  if (primary) {
    const s = scale(state, r);
    const b = bounds(primary);
    x = clamp(r.left + (b.left + b.right) / 2 * s, r.left, r.right);
    y = clamp(r.top + (b.top + b.bottom) / 2 * s, r.top, r.bottom);
  }

  call(state, 'OpenMenuFromJs', x, y, ids, true);
}

function setSelection(state, ids) {
  state.options.selectedIds = ids.slice();
  updateGroup(state);
  call(state, 'SelectFromJs', ids.slice());
}

function apply(state, id, box) {
  const el = boxElement(state, id);
  if (!el) { return; }
  const w = state.options.canvasWidth;
  const h = state.options.canvasHeight;
  el.style.left = pct(box.x / w);
  el.style.top = pct(box.y / h);
  el.style.width = pct(box.width / w);
  el.style.height = pct(box.height / h);
  el.style.transform = box.rotation ? 'rotate(' + box.rotation + 'deg)' : '';
}

/** The dashed outline around everything picked, when more than one thing is. */
function updateGroup(state) {
  const el = part(state, '.arrange-group');
  if (!el) { return; }
  const ids = state.options.selectedIds;
  const boxes = ids.length > 1 ? ids.map(i => currentBox(state, i)).filter(Boolean) : [];
  if (boxes.length < 2) {
    el.classList.remove('is-shown');
    return;
  }

  const u = unionBounds(boxes);
  const w = state.options.canvasWidth;
  const h = state.options.canvasHeight;
  el.style.left = pct(u.left / w);
  el.style.top = pct(u.top / h);
  el.style.width = pct((u.right - u.left) / w);
  el.style.height = pct((u.bottom - u.top) / h);
  el.classList.add('is-shown');
}

function drawGuides(state, guides) {
  const key = (guides || []).map(g => (g.vertical ? 'v' : 'h') + g.position.toFixed(1)).join('|');
  if (key === state.guideKey) { return; }
  state.guideKey = key;
  const layer = part(state, '.arrange-guides');
  if (!layer) { return; }
  layer.replaceChildren(...(guides || []).map(g => {
    const el = document.createElement('div');
    el.className = 'arrange-guide js-guide ' + (g.vertical ? 'vertical' : 'horizontal');
    if (g.vertical) { el.style.left = pct(g.position / state.options.canvasWidth); } else { el.style.top = pct(g.position / state.options.canvasHeight); }
    return el;
  }));
}

function setHover(state, item) {
  const id = item ? item.id : null;
  if (state.hoverId !== id) {
    const old = state.hoverId != null ? boxElement(state, state.hoverId) : null;
    if (old) { old.classList.remove('is-hover'); }
    const el = id != null ? boxElement(state, id) : null;
    if (el) { el.classList.add('is-hover'); }
    state.hoverId = id;
  }

  state.root.style.cursor = item ? (item.editable ? 'move' : 'pointer') : '';
}

function focusBox(state, id) {
  const el = boxElement(state, id);
  if (el) { try { el.focus({ preventScroll: true }); } catch { } } else { focusRoot(state); }
}

function focusRoot(state) {
  try { state.root.focus({ preventScroll: true }); } catch { }
}

function boxElement(state, id) {
  const known = state.elements.get(id);
  if (known && known.isConnected) { return known; }
  const el = state.root.querySelector('[data-item-id="' + String(id).replace(/[^0-9-]/g, '') + '"]');
  if (el) { state.elements.set(id, el); } else { state.elements.delete(id); }
  return el;
}

function part(state, selector) {
  let el = state.parts[selector];
  if (!el || !el.isConnected) {
    el = state.root.querySelector(selector);
    state.parts[selector] = el;
  }

  return el;
}

/** What's under the pointer, front first. The overlay and other see-through pages over the whole picture only count once picked. */
function hitList(state, pt) {
  const selected = state.options.selectedIds;
  return state.items.filter(i => (!i.passThrough || selected.includes(i.id)) && contains(currentBox(state, i.id) || i.box, pt));
}

function currentBox(state, id) {
  const drag = state.drag;
  if (drag && drag.moved) {
    const i = drag.ids.indexOf(id);
    if (i >= 0) { return drag.boxes[i]; }
  }

  const held = state.held.get(id);
  if (held) { return held.box; }
  const item = find(state, id);
  return item ? item.box : null;
}

/** Tells .NET. The layer may already be gone (another page, or the app closing) when it lands. */
function call(state, method, ...args) {
  try {
    state.dotNet.invokeMethodAsync(method, ...args).catch(err => console.debug('arrange: ' + method + ' failed', err));
  } catch (err) {
    console.debug('arrange: ' + method + ' failed', err);
  }
}

function find(state, id) { return id == null ? null : state.items.find(i => i.id === id) || null; }

function scale(state, rect) {
  const r = rect || state.root.getBoundingClientRect();
  return r.width > 0 ? r.width / state.options.canvasWidth : 1;
}

function toCanvas(state, clientX, clientY, rect) {
  const r = rect || state.root.getBoundingClientRect();
  const s = r.width > 0 ? r.width / state.options.canvasWidth : 1;
  return { x: (clientX - r.left) / s, y: (clientY - r.top) / s };
}

function closest(target, selector) { return target && target.closest ? target.closest(selector) : null; }

function inPopover(target) { return !!closest(target, '[popover]'); }

function normalizeOptions(o) {
  o = o || {};
  return {
    canvasWidth: +o.canvasWidth > 0 ? +o.canvasWidth : 1920,
    canvasHeight: +o.canvasHeight > 0 ? +o.canvasHeight : 1080,
    selectedIds: Array.isArray(o.selectedIds) ? o.selectedIds.filter(i => Number.isFinite(i)) : [],
    snap: o.snap !== false,
    safeZone: o.safeZone && +o.safeZone.width > 0 ? { x: +o.safeZone.x || 0, width: +o.safeZone.width } : null,
  };
}

function normalizeItem(i) {
  const room = i.cropRoom;
  return {
    id: i.id,
    editable: !!i.editable,
    lockAspect: !!i.lockAspect,
    passThrough: !!i.passThrough,
    box: normalizeBox(i.box || {}),
    cropRoom: room ? { left: Math.max(0, +room.left || 0), top: Math.max(0, +room.top || 0), right: Math.max(0, +room.right || 0), bottom: Math.max(0, +room.bottom || 0) } : null,
  };
}

function normalizeBox(box) {
  return { x: +box.x || 0, y: +box.y || 0, width: Math.max(MIN_SIZE, +box.width || MIN_SIZE), height: Math.max(MIN_SIZE, +box.height || MIN_SIZE), rotation: +box.rotation || 0 };
}

function same(a, b) {
  return Math.abs(a.x - b.x) < 1 && Math.abs(a.y - b.y) < 1 && Math.abs(a.width - b.width) < 1 && Math.abs(a.height - b.height) < 1;
}

function pct(fraction) { return (fraction * 100).toFixed(3) + '%'; }

function clamp(value, low, high) { return Math.min(high, Math.max(low, value)); }

function shiftBoxes(boxes, dx, dy) { return dx === 0 && dy === 0 ? boxes : boxes.map(b => ({ ...b, x: b.x + dx, y: b.y + dy })); }

export function contains(box, pt) {
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  const local = rotatePoint({ x: pt.x - cx, y: pt.y - cy }, -(box.rotation || 0) * Math.PI / 180);
  return Math.abs(local.x) <= box.width / 2 && Math.abs(local.y) <= box.height / 2;
}

/** The upright rectangle around a (possibly turned) box. */
export function bounds(box) {
  const cx = box.x + box.width / 2;
  const cy = box.y + box.height / 2;
  const angle = (box.rotation || 0) * Math.PI / 180;
  const corners = [[-1, -1], [1, -1], [1, 1], [-1, 1]].map(([sx, sy]) => rotatePoint({ x: sx * box.width / 2, y: sy * box.height / 2 }, angle));
  const xs = corners.map(c => cx + c.x);
  const ys = corners.map(c => cy + c.y);
  return { left: Math.min(...xs), top: Math.min(...ys), right: Math.max(...xs), bottom: Math.max(...ys) };
}

/** The upright rectangle around several boxes. */
export function unionBounds(boxes) {
  const all = (boxes || []).map(bounds);
  if (all.length === 0) { return { left: 0, top: 0, right: 0, bottom: 0 }; }
  return {
    left: Math.min(...all.map(b => b.left)),
    top: Math.min(...all.map(b => b.top)),
    right: Math.max(...all.map(b => b.right)),
    bottom: Math.max(...all.map(b => b.bottom)),
  };
}

/** Keeps at least a corner of the thing on the picture, so it can always be grabbed again. */
export function keepVisible(options, box) {
  const shift = visibleShift(options, bounds(box));
  return { ...box, x: box.x + shift.dx, y: box.y + shift.dy };
}

function visibleShift(options, b) {
  const w = canvasWidthOf(options);
  const h = canvasHeightOf(options);
  const visibleX = Math.min(MIN_VISIBLE, b.right - b.left);
  const visibleY = Math.min(MIN_VISIBLE, b.bottom - b.top);
  let dx = 0;
  let dy = 0;
  if (b.right < visibleX) { dx = visibleX - b.right; } else if (b.left > w - visibleX) { dx = w - visibleX - b.left; }
  if (b.bottom < visibleY) { dy = visibleY - b.bottom; } else if (b.top > h - visibleY) { dy = h - visibleY - b.top; }
  return { dx, dy };
}

/** The lines things snap to: the picture's edges and middle, the TikTok area, and the edges and middles of other things. */
export function guideLines(options, items, excludeIds) {
  const w = canvasWidthOf(options);
  const h = canvasHeightOf(options);
  const x = [0, w / 2, w];
  const y = [0, h / 2, h];
  const zone = options && options.safeZone;
  if (zone && +zone.width > 0) { x.push(+zone.x || 0, (+zone.x || 0) + zone.width / 2, (+zone.x || 0) + +zone.width); }
  const skip = new Set(excludeIds || []);
  (items || []).forEach(i => {
    if (skip.has(i.id) || i.passThrough) { return; }
    const o = bounds(i.box);
    x.push(o.left, (o.left + o.right) / 2, o.right);
    y.push(o.top, (o.top + o.bottom) / 2, o.bottom);
  });
  return { x, y };
}

/**
 * Snaps the outline around the moving things (its edges or middle) to the nearest line within threshold canvas
 * pixels. Returns how far to shift them and the guides to draw. lines: guideLines(options, items, excludeIds), when
 * the caller already has them.
 */
export function snapMove(options, items, boxes, excludeIds, threshold, lines) {
  lines = lines || guideLines(options, items, excludeIds);
  const u = unionBounds(boxes);
  const sx = nearest([u.left, (u.left + u.right) / 2, u.right], lines.x, threshold);
  const sy = nearest([u.top, (u.top + u.bottom) / 2, u.bottom], lines.y, threshold);
  const guides = [];
  if (sx) { guides.push({ vertical: true, position: sx.guide }); }
  if (sy) { guides.push({ vertical: false, position: sy.guide }); }
  return { dx: sx ? sx.guide - sx.value : 0, dy: sy ? sy.guide - sy.value : 0, guides };
}

/**
 * resize(), then snaps the edges the handle moves to the nearest line. A thing that keeps its shape snaps only the
 * closer of its two moving edges. Turned things don't snap while resizing. lines: as for snapMove.
 */
export function snapResize(options, items, startBox, handle, dx, dy, keepAspect, excludeIds, threshold, lines) {
  const start = normalizeBox(startBox);
  const box = resize(start, handle, dx, dy, keepAspect);
  if (start.rotation) { return { box, guides: [] }; }
  const { sx, sy } = handleSigns(handle);
  lines = lines || guideLines(options, items, excludeIds);
  const snapX = sx === 0 ? null : nearest([sx > 0 ? box.x + box.width : box.x], lines.x, threshold);
  const snapY = sy === 0 ? null : nearest([sy > 0 ? box.y + box.height : box.y], lines.y, threshold);
  if (!snapX && !snapY) { return { box, guides: [] }; }
  const widthTo = guide => (sx > 0 ? guide - box.x : box.x + box.width - guide);
  const heightTo = guide => (sy > 0 ? guide - box.y : box.y + box.height - guide);
  let width = box.width;
  let height = box.height;
  const guides = [];
  if (!keepAspect) {
    if (snapX) { width = widthTo(snapX.guide); guides.push({ vertical: true, position: snapX.guide }); }
    if (snapY) { height = heightTo(snapY.guide); guides.push({ vertical: false, position: snapY.guide }); }
  } else {
    const aspect = start.width / start.height;
    const useX = !!snapX && (!snapY || Math.abs(snapX.guide - snapX.value) <= Math.abs(snapY.guide - snapY.value));
    if (useX) {
      width = widthTo(snapX.guide);
      height = width / aspect;
      guides.push({ vertical: true, position: snapX.guide });
    } else {
      height = heightTo(snapY.guide);
      width = height * aspect;
      guides.push({ vertical: false, position: snapY.guide });
    }
  }

  if (width < MIN_SIZE || height < MIN_SIZE) { return { box, guides: [] }; }
  return { box: place(start, sx, sy, width, height), guides };
}

function nearest(values, guides, threshold) {
  let best = null;
  let distance = Infinity;
  for (const value of values) {
    for (const guide of guides) {
      const d = Math.abs(value - guide);
      if (d <= threshold && d < distance) {
        distance = d;
        best = { value, guide };
      }
    }
  }

  return best;
}

/** Resizes from a handle (n, ne, e, se, s, sw, w, nw), keeping the opposite side or corner still. */
export function resize(startBox, handle, dx, dy, keepAspect) {
  const start = normalizeBox(startBox);
  const { sx, sy } = handleSigns(handle);
  const local = toLocal(start, dx, dy);
  let width = start.width;
  let height = start.height;
  if (sx !== 0) { width = Math.max(MIN_SIZE, start.width + sx * local.x); }
  if (sy !== 0) { height = Math.max(MIN_SIZE, start.height + sy * local.y); }
  if (keepAspect) {
    const aspect = start.width / start.height;
    if (sx !== 0 && sy !== 0) {
      if (Math.abs(local.x) * start.height > Math.abs(local.y) * start.width) { height = width / aspect; } else { width = height * aspect; }
    } else if (sx !== 0) {
      height = width / aspect;
    } else if (sy !== 0) {
      width = height * aspect;
    }

    if (width < MIN_SIZE || height < MIN_SIZE) {
      const grow = Math.max(MIN_SIZE / width, MIN_SIZE / height);
      width *= grow;
      height *= grow;
    }
  }

  return place(start, sx, sy, width, height);
}

/**
 * Alt+drag on a handle: the sides that handle touches move in (trimming the picture) or back out, never further out
 * than the trimmed part (room, box-local canvas pixels per side) and never smaller than MIN_SIZE. The far side stays
 * still. widthChange and heightChange are how much the box grew (negative: trimmed), for ObsLayoutMath.CropByHandle.
 */
export function cropBox(startBox, handle, dx, dy, room) {
  const start = normalizeBox(startBox);
  const r = room || { left: 0, top: 0, right: 0, bottom: 0 };
  const { sx, sy } = handleSigns(handle);
  const local = toLocal(start, dx, dy);
  let widthChange = 0;
  let heightChange = 0;
  if (sx !== 0) { widthChange = clamp(sx * local.x, MIN_SIZE - start.width, Math.max(0, sx > 0 ? r.right : r.left)); }
  if (sy !== 0) { heightChange = clamp(sy * local.y, MIN_SIZE - start.height, Math.max(0, sy > 0 ? r.bottom : r.top)); }
  return { box: place(start, sx, sy, start.width + widthChange, start.height + heightChange), widthChange, heightChange };
}

function handleSigns(handle) {
  const h = String(handle || '');
  return {
    sx: h.indexOf('e') >= 0 ? 1 : (h.indexOf('w') >= 0 ? -1 : 0),
    sy: h.indexOf('s') >= 0 ? 1 : (h.indexOf('n') >= 0 ? -1 : 0),
  };
}

/** A pointer move in the box's own (turned) directions. */
function toLocal(box, dx, dy) {
  const angle = (box.rotation || 0) * Math.PI / 180;
  return { x: Math.cos(angle) * dx + Math.sin(angle) * dy, y: -Math.sin(angle) * dx + Math.cos(angle) * dy };
}

/** A box of the new size whose side or corner opposite the handle stays where it was. */
function place(start, sx, sy, width, height) {
  const angle = (start.rotation || 0) * Math.PI / 180;
  const center = { x: start.x + start.width / 2, y: start.y + start.height / 2 };
  const anchorOld = rotatePoint({ x: -sx * start.width / 2, y: -sy * start.height / 2 }, angle);
  const anchor = { x: center.x + anchorOld.x, y: center.y + anchorOld.y };
  const anchorNew = rotatePoint({ x: -sx * width / 2, y: -sy * height / 2 }, angle);
  const c = { x: anchor.x - anchorNew.x, y: anchor.y - anchorNew.y };
  return { x: c.x - width / 2, y: c.y - height / 2, width, height, rotation: start.rotation };
}

function rotatePoint(p, angle) {
  return { x: Math.cos(angle) * p.x - Math.sin(angle) * p.y, y: Math.sin(angle) * p.x + Math.cos(angle) * p.y };
}

function canvasWidthOf(options) { return options && +options.canvasWidth > 0 ? +options.canvasWidth : 1920; }

function canvasHeightOf(options) { return options && +options.canvasHeight > 0 ? +options.canvasHeight : 1080; }
