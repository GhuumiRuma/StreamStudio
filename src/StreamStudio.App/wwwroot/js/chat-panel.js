// The chat list follows new messages while she's at the newest one. When she scrolls up to read, it stays where she
// is, and the panel offers a button back to the newest messages. Nothing here is read aloud as messages arrive.
const NEAR_BOTTOM = 24;
const lists = new WeakMap();

/** True when the list shows its newest message (or is within a few pixels of it). */
export function isNearBottom(scrollTop, scrollHeight, clientHeight, slack = NEAR_BOTTOM) {
  return scrollHeight - clientHeight - scrollTop <= slack;
}

/**
 * Whether .NET needs to hear about a scroll: only when she moves away from the newest messages or back to them, so
 * scrolling doesn't call .NET on every frame. Returns the new state, or null when nothing changed.
 */
export function pinnedChange(wasPinned, scrollTop, scrollHeight, clientHeight) {
  const pinned = isNearBottom(scrollTop, scrollHeight, clientHeight);
  return pinned === wasPinned ? null : pinned;
}

/**
 * Starts watching the list and shows its newest message. While she's at the newest message, new ones are followed
 * here, right after they're added and before they're drawn, so the list never jumps and .NET isn't asked each time.
 */
export function attach(list, dotNet) {
  if (!list) { return; }
  detach(list);
  const state = { pinned: true, onScroll: null, follow: null, observer: null, resize: null };
  state.follow = () => { if (state.pinned) { list.scrollTop = list.scrollHeight; } };
  state.onScroll = () => {
    const change = pinnedChange(state.pinned, list.scrollTop, list.scrollHeight, list.clientHeight);
    if (change === null) { return; }
    state.pinned = change;
    try { dotNet.invokeMethodAsync('SetPinned', change).catch(() => { }); } catch { }
  };
  list.addEventListener('scroll', state.onScroll, { passive: true });
  // Emotes arrive after their message and make it taller ('load' doesn't bubble, so listen while it travels down).
  list.addEventListener('load', state.follow, true);
  if (typeof MutationObserver === 'function') {
    state.observer = new MutationObserver(state.follow);
    state.observer.observe(list, { childList: true });
  }
  if (typeof ResizeObserver === 'function') {
    state.resize = new ResizeObserver(state.follow);
    state.resize.observe(list);
  }
  lists.set(list, state);
  scrollToNewest(list);
}

export function detach(list) {
  const state = list ? lists.get(list) : null;
  if (!state) { return; }
  list.removeEventListener('scroll', state.onScroll);
  list.removeEventListener('load', state.follow, true);
  state.observer?.disconnect();
  state.resize?.disconnect();
  lists.delete(list);
}

/**
 * Shows the newest message, and follows new ones again. With `focus`, the list takes the keyboard focus, because the
 * "new messages" button she just pressed goes away and her place on the page would otherwise be lost.
 */
export function scrollToNewest(list, focus = false) {
  if (!list) { return; }
  const state = lists.get(list);
  if (state) { state.pinned = true; }
  list.scrollTop = list.scrollHeight;
  if (focus) {
    try { list.focus({ preventScroll: true }); } catch { }
  }
}