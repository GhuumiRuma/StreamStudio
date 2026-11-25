// Keyboard shortcuts for one list item (a card or a row): F2 renames, Ctrl+D duplicates, Delete deletes, Alt+Up and
// Alt+Down move it. They act only on the item that has focus, and never while she is typing in a field.
const handlers = new WeakMap();

function isTyping(target) {
  if (!target || !target.closest) { return false; }
  return !!target.closest('input, textarea, select, fluent-text-field, fluent-text-area, fluent-number-field, fluent-select, fluent-combobox, [contenteditable=""], [contenteditable="true"], [role="menu"]');
}

/** True when the key came from the card itself or its ⋯ button, never from a control inside it (a shortcut recorder, a field, a nested item). */
export function shouldHandle(e, item) {
  if (e.defaultPrevented || e.repeat) { return false; }
  const origin = (e.composedPath && e.composedPath()[0]) || e.target;
  if (origin === item) { return true; }
  if (!origin || !origin.matches) { return false; }
  if (isTyping(origin)) { return false; }
  return origin.matches('.ss-item-menu-button') && origin.closest('[data-item-id]') === item;
}

export function commandFor(e) {
  if (e.key === 'F2' && !e.ctrlKey && !e.altKey) { return 'rename'; }
  if ((e.key === 'd' || e.key === 'D') && e.ctrlKey && !e.altKey && !e.shiftKey) { return 'duplicate'; }
  if (e.key === 'Delete' && !e.ctrlKey && !e.altKey) { return 'delete'; }
  if (e.key === 'ArrowUp' && e.altKey && !e.ctrlKey) { return 'moveUp'; }
  if (e.key === 'ArrowDown' && e.altKey && !e.ctrlKey) { return 'moveDown'; }
  return null;
}

/** Focuses the item's name field so it can be typed over. Returns false when it has none. */
export function rename(item) {
  const field = item && item.querySelector('[data-item-rename]');
  if (!field) { return false; }
  field.focus();
  if (field.select) { field.select(); }
  return true;
}

/** Focuses the name field of the item the button belongs to. */
export function renameFrom(button) {
  return rename(button && button.closest('[data-item-id]'));
}

export function attach(button, dotNet) {
  const item = button && button.closest('[data-item-id]');
  if (!item) { return; }
  detach(button);
  const handler = (e) => {
    const command = commandFor(e);
    if (!command || !shouldHandle(e, item)) { return; }
    e.preventDefault();
    e.stopPropagation();
    if (command === 'rename' && rename(item)) { return; }
    dotNet.invokeMethodAsync('RunFromKey', command);
  };
  item.addEventListener('keydown', handler);
  handlers.set(button, { item, handler });
  // Shows the keys are live, so a test (or anything else) can wait for it.
  item.setAttribute('data-item-keys', '');
}

export function detach(button) {
  const entry = handlers.get(button);
  if (!entry) { return; }
  entry.item.removeEventListener('keydown', entry.handler);
  entry.item.removeAttribute('data-item-keys');
  handlers.delete(button);
}
