// A small menu in the browser's top layer (popover="auto"). It opens at a point or under a button, keeps itself inside
// the window, moves focus with the arrow keys and gives focus back to where it was when it closes.
const MARGIN = 8;
const GAP = 4;
const menus = new WeakMap();

/** Opens the menu. Returns false when the browser couldn't show it. */
export function open(menu, dotNet, clientX, clientY, anchor, keyboard) {
  if (!menu || typeof menu.showPopover !== 'function') { return false; }
  const state = wire(menu);
  state.dotNet = dotNet;
  const active = document.activeElement;
  state.returnFocus = active && active !== document.body && !menu.contains(active) ? active : null;
  if (isOpen(menu)) { try { menu.hidePopover(); } catch { } }
  menu.style.left = '0px';
  menu.style.top = '0px';
  try { menu.showPopover(); } catch { return false; }
  const size = menu.getBoundingClientRect();
  const spot = anchor && anchor.getBoundingClientRect ? anchor.getBoundingClientRect() : null;
  const place = position(
    spot ? { left: spot.left, top: spot.top, right: spot.right, bottom: spot.bottom } : { left: +clientX || 0, top: +clientY || 0, right: +clientX || 0, bottom: +clientY || 0 },
    { width: size.width, height: size.height },
    { width: window.innerWidth, height: window.innerHeight },
    !!spot);
  menu.style.left = place.left + 'px';
  menu.style.top = place.top + 'px';
  const items = menuItems(menu);
  if (keyboard && items.length > 0) { items[0].focus({ preventScroll: true }); } else { menu.focus({ preventScroll: true }); }
  return true;
}

export function close(menu) {
  if (menu && isOpen(menu)) { try { menu.hidePopover(); } catch { } }
}

/**
 * Where the menu goes: below and to the right of the point (or under the button, lined up with its left edge), flipped
 * up or left when it would leave the window, and never closer than MARGIN to the window's edge.
 */
export function position(spot, size, viewport, underButton) {
  let left = spot.left;
  let top = underButton ? spot.bottom + GAP : spot.top;
  if (left + size.width > viewport.width - MARGIN) { left = (underButton ? spot.right : spot.left) - size.width; }
  if (top + size.height > viewport.height - MARGIN) { top = (underButton ? spot.top - GAP : spot.top) - size.height; }
  left = Math.max(MARGIN, Math.min(left, viewport.width - MARGIN - size.width));
  top = Math.max(MARGIN, Math.min(top, viewport.height - MARGIN - size.height));
  return { left: Math.round(left), top: Math.round(top) };
}

function wire(menu) {
  let state = menus.get(menu);
  if (state) { return state; }
  state = { dotNet: null, returnFocus: null };
  menu.addEventListener('toggle', e => {
    if (e.newState !== 'closed') { return; }
    const focus = document.activeElement;
    const lost = !focus || focus === document.body || menu.contains(focus);
    if (lost && state.returnFocus && state.returnFocus.isConnected) {
      try { state.returnFocus.focus({ preventScroll: true }); } catch { }
    }
    state.returnFocus = null;
    if (state.dotNet) { state.dotNet.invokeMethodAsync('ClosedFromJs').catch(() => { }); }
  });
  menu.addEventListener('keydown', e => {
    const items = menuItems(menu);
    const index = items.indexOf(document.activeElement);
    let next = -1;
    switch (e.key) {
      case 'ArrowDown': next = index < 0 ? 0 : (index + 1) % items.length; break;
      case 'ArrowUp': next = index < 0 ? items.length - 1 : (index - 1 + items.length) % items.length; break;
      case 'Home': next = 0; break;
      case 'End': next = items.length - 1; break;
      case 'Tab':
        e.preventDefault();
        close(menu);
        return;
      case 'Escape':
        // Closes the menu only. Left alone, the same key would also close a dialog the menu sits in.
        e.preventDefault();
        e.stopPropagation();
        close(menu);
        return;
      default: return;
    }

    e.preventDefault();
    e.stopPropagation();
    if (next >= 0 && items[next]) { items[next].focus({ preventScroll: true }); }
  });
  menus.set(menu, state);
  return state;
}

function menuItems(menu) { return [...menu.querySelectorAll('[data-menu-item]')]; }

function isOpen(menu) {
  try { return menu.matches(':popover-open'); } catch { return false; }
}
