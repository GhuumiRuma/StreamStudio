import test from 'node:test';
import assert from 'node:assert/strict';
import { isNearBottom, pinnedChange, attach, detach, scrollToNewest } from '../../../src/StreamStudio.App/wwwroot/js/chat-panel.js';

// A chat list as the script sees it: how far it's scrolled, how tall it is, and its listeners.
function fakeList({ scrollHeight = 1000, clientHeight = 200 } = {}) {
  const listeners = [];
  const captureOf = options => options === true || options?.capture === true;
  return {
    scrollTop: 0,
    scrollHeight,
    clientHeight,
    listeners,
    addEventListener(type, fn, options) { listeners.push({ type, fn, capture: captureOf(options) }); },
    removeEventListener(type, fn, options) {
      const i = listeners.findIndex(l => l.type === type && l.fn === fn && l.capture === captureOf(options));
      if (i >= 0) { listeners.splice(i, 1); }
    },
    fire(type) { for (const l of listeners.filter(l => l.type === type)) { l.fn(); } },
    scrollTo(top) { this.scrollTop = top; this.fire('scroll'); },
    grow(by) { this.scrollHeight += by; },
    focusCalls: [],
    focus(options) { this.focusCalls.push(options); },
  };
}

function fakeDotNet() {
  const calls = [];
  return { calls, invokeMethodAsync(name, ...args) { calls.push([name, ...args]); return Promise.resolve(); } };
}

class FakeObserver {
  static made = [];
  constructor(callback) { this.callback = callback; this.target = null; FakeObserver.made.push(this); }
  observe(target) { this.target = target; }
  disconnect() { this.target = null; }
  notify() { if (this.target) { this.callback([], this); } }
}

function withObservers(run) {
  FakeObserver.made = [];
  globalThis.MutationObserver = FakeObserver;
  globalThis.ResizeObserver = FakeObserver;
  try { return run(); }
  finally { delete globalThis.MutationObserver; delete globalThis.ResizeObserver; }
}

test('she is at the newest message when the list is scrolled to the bottom, or nearly', () => {
  assert.equal(isNearBottom(800, 1000, 200), true);
  assert.equal(isNearBottom(776, 1000, 200), true);
  assert.equal(isNearBottom(775, 1000, 200), false);
  assert.equal(isNearBottom(0, 1000, 200), false);
  assert.equal(isNearBottom(0, 150, 200), true, 'a short list always shows its newest message');
  assert.equal(isNearBottom(700, 1000, 200, 100), true);
});

test('.NET only hears when she moves away from the newest messages or back to them', () => {
  assert.equal(pinnedChange(true, 800, 1000, 200), null);
  assert.equal(pinnedChange(true, 300, 1000, 200), false);
  assert.equal(pinnedChange(false, 200, 1000, 200), null);
  assert.equal(pinnedChange(false, 800, 1000, 200), true);
});

test('attaching shows the newest message, and scrolling tells .NET once each way', async () => {
  const list = fakeList();
  const dotNet = fakeDotNet();
  attach(list, dotNet);
  assert.equal(list.scrollTop, 1000);

  list.scrollTo(400);
  list.scrollTo(300);
  list.scrollTo(100);
  assert.deepEqual(dotNet.calls, [['SetPinned', false]]);

  list.scrollTo(800);
  list.scrollTo(790);
  assert.deepEqual(dotNet.calls, [['SetPinned', false], ['SetPinned', true]]);
  detach(list);
});

test('new messages are followed while she is at the newest one, and not while she reads', () => withObservers(() => {
  const list = fakeList();
  attach(list, fakeDotNet());
  const [added, resized] = FakeObserver.made;
  assert.equal(added.target, list);
  assert.equal(resized.target, list);

  list.grow(60);
  added.notify();
  assert.equal(list.scrollTop, 1060);

  list.scrollTo(200);
  list.grow(60);
  added.notify();
  resized.notify();
  list.fire('load');
  assert.equal(list.scrollTop, 200, 'the list holds still while she reads');

  list.scrollTo(list.scrollHeight - list.clientHeight);
  list.grow(40);
  list.fire('load');
  assert.equal(list.scrollTop, list.scrollHeight, 'an emote that loads late keeps the newest message in view');
  detach(list);
}));

test('the new messages button takes her back to the newest and follows again, without asking .NET', () => withObservers(() => {
  const list = fakeList();
  const dotNet = fakeDotNet();
  attach(list, dotNet);
  list.scrollTo(100);
  assert.deepEqual(dotNet.calls, [['SetPinned', false]]);

  list.grow(200);
  scrollToNewest(list);
  assert.equal(list.scrollTop, 1200);
  list.fire('scroll');
  assert.deepEqual(dotNet.calls, [['SetPinned', false]]);

  list.grow(50);
  FakeObserver.made[0].notify();
  assert.equal(list.scrollTop, 1250);
  detach(list);
}));

test('the new messages button hands the keyboard focus to the list, without moving the page', () => {
  const list = fakeList();
  attach(list, fakeDotNet());
  assert.deepEqual(list.focusCalls, [], 'opening the list leaves the focus where it is');

  list.scrollTo(100);
  scrollToNewest(list);
  assert.deepEqual(list.focusCalls, [], 'following again on its own leaves the focus where it is');

  list.scrollTo(100);
  scrollToNewest(list, true);
  assert.equal(list.scrollTop, list.scrollHeight);
  assert.deepEqual(list.focusCalls, [{ preventScroll: true }]);

  const stubborn = fakeList();
  stubborn.focus = () => { throw new Error('the page is closing'); };
  assert.doesNotThrow(() => scrollToNewest(stubborn, true));
  assert.equal(stubborn.scrollTop, stubborn.scrollHeight);
  detach(list);
});

test('detaching stops listening and watching', () => withObservers(() => {
  const list = fakeList();
  const dotNet = fakeDotNet();
  attach(list, dotNet);
  assert.equal(list.listeners.length, 2);

  detach(list);
  assert.equal(list.listeners.length, 0);
  assert.ok(FakeObserver.made.every(o => o.target === null));
  list.scrollTo(0);
  assert.deepEqual(dotNet.calls, []);

  detach(list);
  detach(null);
}));

test('attaching twice keeps one set of listeners', () => {
  const list = fakeList();
  attach(list, fakeDotNet());
  attach(list, fakeDotNet());
  assert.equal(list.listeners.length, 2);
  detach(list);
  assert.equal(list.listeners.length, 0);
});

test('a missing list or a closed page does nothing', async () => {
  attach(null, fakeDotNet());
  scrollToNewest(null);

  const list = fakeList();
  attach(list, { invokeMethodAsync() { throw new Error('the page is closing'); } });
  assert.doesNotThrow(() => list.scrollTo(0));
  detach(list);

  const rejecting = fakeList();
  attach(rejecting, { invokeMethodAsync() { return Promise.reject(new Error('the page is closing')); } });
  assert.doesNotThrow(() => rejecting.scrollTo(0));
  await new Promise(resolve => setImmediate(resolve));
  detach(rejecting);
});
