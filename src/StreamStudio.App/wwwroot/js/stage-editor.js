const STAGE_W = 1920;
const STAGE_H = 1080;
const MIN_SIZE = 24;
const MIN_VISIBLE = 40;
let nextId = 1;
const instances = new Map();

export function attach(root, dotNet) {
  // The page moved on before the editor started, so its box is already gone.
  if (!root) { return 0; }
  const id = nextId++;
  const state = { id, root, dotNet, items: [], itemMap: new Map(), options: {}, drag: null, raf: 0, commitTimer: 0, lastCommit: 0, overrideUntil: 0, lastBox: null, commits: 0 };
  root.__stageEditorState = state;
  window.__stageEditorMetrics = () => ({ commits: state.commits, dragging: !!state.drag });
  state.pointerDown = e => onPointerDown(state, e);
  state.pointerMove = e => onPointerMove(state, e);
  state.pointerUp = e => onPointerUp(state, e);
  state.keyDown = e => onKeyDown(state, e);
  root.addEventListener('pointerdown', state.pointerDown, true);
  root.addEventListener('pointermove', state.pointerMove, true);
  root.addEventListener('pointerup', state.pointerUp, true);
  root.addEventListener('pointercancel', state.pointerUp, true);
  root.addEventListener('keydown', state.keyDown, true);
  instances.set(id, state);
  return id;
}

export function detach(id) {
  const state = instances.get(id);
  if (!state) { return; }
  state.root.removeEventListener('pointerdown', state.pointerDown, true);
  state.root.removeEventListener('pointermove', state.pointerMove, true);
  state.root.removeEventListener('pointerup', state.pointerUp, true);
  state.root.removeEventListener('pointercancel', state.pointerUp, true);
  state.root.removeEventListener('keydown', state.keyDown, true);
  if (state.raf) { cancelAnimationFrame(state.raf); }
  instances.delete(id);
}

export function setItems(id, items, options) {
  const state = instances.get(id);
  if (!state) { return; }
  state.items = (items || []).map(normalizeItem);
  state.itemMap = new Map(state.items.map(i => [keyOf(i.kind, i.id), i]));
  state.options = options || {};
  if (!state.drag && state.lastBox && performance.now() < state.overrideUntil) {
    applyBoth(state, state.lastBox.kind, state.lastBox.id, state.lastBox.box);
  }
}

export function getMetrics(id) {
  const state = instances.get(id);
  if (!state) { return null; }
  return { commits: state.commits, dragging: !!state.drag };
}

function normalizeItem(item) {
  return { kind: item.kind, id: item.id, editable: !!item.editable, lockAspect: !!item.lockAspect, selected: !!item.selected, box: normalizeBox(item.box || {}) };
}

function keyOf(kind, id) { return kind + ':' + id; }

function normalizeBox(box) {
  return { x: +box.x || 0, y: +box.y || 0, width: Math.max(MIN_SIZE, +box.width || 100), height: Math.max(MIN_SIZE, +box.height || 100), rotation: +box.rotation || 0, z: box.z == null ? 0 : +box.z };
}

function onPointerDown(state, event) {
  const boxEl = event.target.closest('[data-stage-box]');
  if (!boxEl || !state.root.contains(boxEl)) { return; }
  const item = state.itemMap.get(keyOf(boxEl.dataset.kind, boxEl.dataset.id));
  if (!item || !item.editable) { return; }
  const handleEl = event.target.closest('[data-handle]');
  const handle = handleEl && boxEl.contains(handleEl) ? handleEl.dataset.handle : 'move';
  event.preventDefault();
  event.stopPropagation();
  try { boxEl.setPointerCapture(event.pointerId); } catch { }
  const start = clientToStage(state, event.clientX, event.clientY);
  state.drag = { kind: item.kind, id: item.id, pointerId: event.pointerId, handle, start, startBox: copyBox(item.box), currentBox: copyBox(item.box), target: boxEl, shift: event.shiftKey, alt: event.altKey, lockAspect: item.lockAspect, guides: [] };
  state.lastCommit = 0;
  state.commits = 0;
  state.dotNet.invokeMethodAsync('SelectFromJs', item.kind, item.id);
  state.dotNet.invokeMethodAsync('BeginDragFromJs', item.kind, item.id);
  scheduleFrame(state);
}

function onPointerMove(state, event) {
  const drag = state.drag;
  if (!drag || event.pointerId !== drag.pointerId) { return; }
  event.preventDefault();
  const pt = clientToStage(state, event.clientX, event.clientY);
  const dx = pt.x - drag.start.x;
  const dy = pt.y - drag.start.y;
  let box;
  let guides = [];
  if (drag.handle === 'move') {
    box = keepVisible({ ...drag.startBox, x: drag.startBox.x + dx, y: drag.startBox.y + dy });
    const snapped = snapBox(box, state.items.filter(i => i.kind !== drag.kind || i.id !== drag.id).map(i => i.box), state.options, currentScale(state), event.altKey);
    box = snapped.box;
    guides = snapped.guides;
  } else if (drag.handle === 'rotate') {
    const cx = drag.startBox.x + drag.startBox.width / 2;
    const cy = drag.startBox.y + drag.startBox.height / 2;
    box = rotateBox(drag.startBox, Math.atan2(pt.y - cy, pt.x - cx) * 180 / Math.PI + 90, event.shiftKey);
  } else {
    box = resizeBox(drag.startBox, drag.handle, dx, dy, drag.lockAspect || event.shiftKey);
  }
  drag.currentBox = box;
  drag.guides = guides;
  state.lastBox = { kind: drag.kind, id: drag.id, box: copyBox(box) };
  state.overrideUntil = performance.now() + 1000;
  scheduleFrame(state);
  const now = performance.now();
  if (now - state.lastCommit >= 100) {
    commit(state, false);
    state.lastCommit = now;
  }
}

function onPointerUp(state, event) {
  const drag = state.drag;
  if (!drag || event.pointerId !== drag.pointerId) { return; }
  event.preventDefault();
  try { drag.target.releasePointerCapture(event.pointerId); } catch { }
  commit(state, true);
  state.lastBox = { kind: drag.kind, id: drag.id, box: copyBox(drag.currentBox) };
  state.overrideUntil = performance.now() + 1000;
  clearGuides(state);
  state.drag = null;
  scheduleFrame(state);
}

function onKeyDown(state, event) {
  const tag = event.target && event.target.tagName ? event.target.tagName.toLowerCase() : '';
  if (tag === 'input' || tag === 'select' || tag === 'textarea' || event.target.isContentEditable) { return; }
  const selected = state.options && state.options.selectedId;
  if (!selected) { return; }
  if (event.key === 'ArrowLeft' || event.key === 'ArrowRight' || event.key === 'ArrowUp' || event.key === 'ArrowDown' || event.key === 'Delete' || event.key === 'Backspace' || event.key === 'Escape') {
    event.preventDefault();
  }
}

function commit(state, final) {
  const drag = state.drag;
  if (!drag) { return; }
  state.commits++;
  state.dotNet.invokeMethodAsync('CommitBoxFromJs', drag.kind, drag.id, toDotNetBox(drag.currentBox), !!final);
}

function scheduleFrame(state) {
  if (state.raf) { return; }
  state.raf = requestAnimationFrame(() => {
    state.raf = 0;
    if (state.drag) {
      applyBoth(state, state.drag.kind, state.drag.id, state.drag.currentBox);
      drawGuides(state, state.drag.guides);
      scheduleFrame(state);
    } else if (state.lastBox && performance.now() < state.overrideUntil) {
      applyBoth(state, state.lastBox.kind, state.lastBox.id, state.lastBox.box);
      scheduleFrame(state);
    }
  });
}

function applyBoth(state, kind, id, box) {
  const selection = state.root.querySelector('[data-stage-box][data-kind="' + cssEscape(kind) + '"][data-id="' + cssEscape(id) + '"]');
  if (selection) { applySelectionBox(selection, box); }
  const preview = previewItem(state, kind, id);
  if (preview) { applyPreviewBox(preview, box); }
}

function previewItem(state, kind, id) {
  if (kind === 'chat') { return state.root.querySelector('.streamstudio-stage-preview .chat-layer'); }
  return state.root.querySelector('.streamstudio-stage-preview .ss-item[data-item-kind="' + cssEscape(kind) + '"][data-item-id="' + cssEscape(id) + '"]');
}

function applySelectionBox(el, box) {
  el.style.left = (box.x / STAGE_W * 100) + '%';
  el.style.top = (box.y / STAGE_H * 100) + '%';
  el.style.width = (box.width / STAGE_W * 100) + '%';
  el.style.height = (box.height / STAGE_H * 100) + '%';
  el.style.transform = 'rotate(' + box.rotation + 'deg)';
}

function applyPreviewBox(el, box) {
  el.style.left = box.x + 'px';
  el.style.top = box.y + 'px';
  el.style.width = box.width + 'px';
  el.style.height = box.height + 'px';
  el.style.transform = 'rotate(' + box.rotation + 'deg)';
}

function drawGuides(state, guides) {
  clearGuides(state);
  const layer = state.root.querySelector('.interaction-layer');
  if (!layer) { return; }
  (guides || []).forEach(g => {
    const el = document.createElement('div');
    el.className = 'snap-guide js-guide ' + (g.vertical ? 'vertical' : 'horizontal');
    if (g.vertical) { el.style.left = (g.position / STAGE_W * 100) + '%'; } else { el.style.top = (g.position / STAGE_H * 100) + '%'; }
    layer.appendChild(el);
  });
}

function clearGuides(state) { state.root.querySelectorAll('.js-guide').forEach(el => el.remove()); }
function cssEscape(value) { return String(value).replace(/\\/g, '\\\\').replace(/"/g, '\\"'); }
function toDotNetBox(box) { return { x: box.x, y: box.y, width: box.width, height: box.height, rotation: box.rotation, z: Math.round(box.z || 0) }; }
function copyBox(box) { return { x: box.x, y: box.y, width: box.width, height: box.height, rotation: box.rotation, z: box.z }; }

function currentScale(state) {
  const frame = state.root.querySelector('.stage-frame');
  const r = frame.getBoundingClientRect();
  return Math.min(r.width / STAGE_W, r.height / STAGE_H);
}

function clientToStage(state, clientX, clientY) {
  const frame = state.root.querySelector('.stage-frame');
  const r = frame.getBoundingClientRect();
  const scale = Math.min(r.width / STAGE_W, r.height / STAGE_H);
  const ox = (r.width - STAGE_W * scale) / 2;
  const oy = (r.height - STAGE_H * scale) / 2;
  return { x: (clientX - r.left - ox) / scale, y: (clientY - r.top - oy) / scale };
}

export function keepVisible(box) {
  const result = normalizeBox(box);
  const visibleX = Math.min(MIN_VISIBLE, result.width);
  const visibleY = Math.min(MIN_VISIBLE, result.height);
  result.x = clamp(result.x, -result.width + visibleX, STAGE_W - visibleX);
  result.y = clamp(result.y, -result.height + visibleY, STAGE_H - visibleY);
  return result;
}

export function rotateBox(start, rotation, snap) {
  const result = copyBox(normalizeBox(start));
  let value = snap ? Math.round(rotation / 15) * 15 : rotation;
  value %= 360;
  if (value < -180) { value += 360; }
  if (value > 180) { value -= 360; }
  result.rotation = value;
  return result;
}

export function resizeBox(startBox, handle, dx, dy, keepAspect) {
  const start = normalizeBox(startBox);
  const sx = handle.indexOf('e') >= 0 ? 1 : (handle.indexOf('w') >= 0 ? -1 : 0);
  const sy = handle.indexOf('s') >= 0 ? 1 : (handle.indexOf('n') >= 0 ? -1 : 0);
  const angle = (start.rotation || 0) * Math.PI / 180;
  const localDx = Math.cos(angle) * dx + Math.sin(angle) * dy;
  const localDy = -Math.sin(angle) * dx + Math.cos(angle) * dy;
  let width = start.width;
  let height = start.height;
  if (sx !== 0) { width = Math.max(MIN_SIZE, start.width + sx * localDx); }
  if (sy !== 0) { height = Math.max(MIN_SIZE, start.height + sy * localDy); }
  if (keepAspect && start.width > 0 && start.height > 0) {
    const aspect = start.width / start.height;
    if (sx !== 0 && sy !== 0) {
      if (Math.abs(localDx) > Math.abs(localDy)) { height = width / aspect; } else { width = height * aspect; }
    } else if (sx !== 0) { height = width / aspect; }
    else if (sy !== 0) { width = height * aspect; }
  }
  const oldCenter = { x: start.x + start.width / 2, y: start.y + start.height / 2 };
  const anchorOld = rotatePoint({ x: sx === 0 ? 0 : -sx * start.width / 2, y: sy === 0 ? 0 : -sy * start.height / 2 }, angle);
  const anchor = { x: oldCenter.x + anchorOld.x, y: oldCenter.y + anchorOld.y };
  const anchorNewLocal = { x: sx === 0 ? 0 : -sx * width / 2, y: sy === 0 ? 0 : -sy * height / 2 };
  const anchorNew = rotatePoint(anchorNewLocal, angle);
  const center = { x: anchor.x - anchorNew.x, y: anchor.y - anchorNew.y };
  return keepVisible({ x: center.x - width / 2, y: center.y - height / 2, width, height, rotation: start.rotation, z: start.z });
}

export function snapBox(box, otherBoxes, options, scale, disabled) {
  let result = normalizeBox(box);
  if (disabled) { return { box: result, guides: [] }; }
  const threshold = 8 / Math.max(0.05, scale || 1);
  const xGuides = [0, STAGE_W / 2, STAGE_W];
  const yGuides = [0, STAGE_H / 2, STAGE_H];
  if (options && options.showSafeZone) {
    xGuides.push(+options.safeLeft || 656.25, (+options.safeLeft || 656.25) + (+options.safeWidth || 607.5) / 2, +options.safeRight || 1263.75);
  }
  (otherBoxes || []).forEach(b => {
    b = normalizeBox(b);
    xGuides.push(b.x, b.x + b.width / 2, b.x + b.width);
    yGuides.push(b.y, b.y + b.height / 2, b.y + b.height);
  });
  const xs = [{ value: result.x, offset: 0 }, { value: result.x + result.width / 2, offset: result.width / 2 }, { value: result.x + result.width, offset: result.width }];
  const ys = [{ value: result.y, offset: 0 }, { value: result.y + result.height / 2, offset: result.height / 2 }, { value: result.y + result.height, offset: result.height }];
  const sx = nearest(xs, xGuides, threshold);
  const sy = nearest(ys, yGuides, threshold);
  const guides = [];
  if (sx) { result.x += sx.guide - sx.value; guides.push({ vertical: true, position: sx.guide }); }
  if (sy) { result.y += sy.guide - sy.value; guides.push({ vertical: false, position: sy.guide }); }
  return { box: keepVisible(result), guides };
}

function nearest(values, guides, threshold) {
  let best = null;
  let distance = Infinity;
  values.forEach(v => guides.forEach(g => {
    const d = Math.abs(v.value - g);
    if (d <= threshold && d < distance) { distance = d; best = { value: v.value, guide: g }; }
  }));
  return best;
}

function rotatePoint(p, angle) { return { x: Math.cos(angle) * p.x - Math.sin(angle) * p.y, y: Math.sin(angle) * p.x + Math.cos(angle) * p.y }; }
function clamp(value, min, max) { return Math.min(max, Math.max(min, value)); }
