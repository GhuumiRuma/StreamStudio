import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

// The two small scripts that tell the app about script problems in its page and in the overlay. Each is loaded the way
// the page loads it, in a context with a fake window.
const appSource = readFileSync(new URL('../../../src/StreamStudio.App/wwwroot/js/error-bridge.js', import.meta.url), 'utf8');
const overlaySource = readFileSync(new URL('../../../src/StreamStudio.Overlay/wwwroot/overlay-errors.js', import.meta.url), 'utf8');
const bootSource = readFileSync(new URL('../../../src/StreamStudio.Overlay/wwwroot/overlay-boot.js', import.meta.url), 'utf8');

function load(source, extra = {}) {
  const listeners = {};
  const window = {
    addEventListener: (type, listener) => { listeners[type] = listener; },
    ...extra
  };
  vm.runInNewContext(source, { window, String, JSON, Error });
  return { window, listeners };
}

test('the app page posts a problem with the prefix, cut short', () => {
  const posted = [];
  const { listeners } = load(appSource, { chrome: { webview: { postMessage: m => posted.push(m) } } });
  listeners.error({ message: 'x'.repeat(1000), filename: 'app.js', lineno: 3, colno: 4 });
  assert.equal(posted.length, 1);
  assert.ok(posted[0].startsWith('ss-script-problem:'));
  const body = JSON.parse(posted[0].slice('ss-script-problem:'.length));
  assert.equal(body.kind, 'error');
  assert.equal(body.message.length, 300);
  assert.equal(body.line, 3);
});

test('the app page stops after twenty and never throws without the app', () => {
  const posted = [];
  const { listeners } = load(appSource, { chrome: { webview: { postMessage: m => posted.push(m) } } });
  for (let i = 0; i < 50; i++) listeners.error({ message: 'm' });
  assert.equal(posted.length, 20);
  const bare = load(appSource);
  assert.doesNotThrow(() => bare.listeners.unhandledrejection({ reason: new Error('late') }));
});

test('the overlay keeps up to five until its connection is up, then sends them', () => {
  const { window, listeners } = load(overlaySource);
  for (let i = 0; i < 8; i++) listeners.error({ message: 'm' + i });
  const sent = [];
  window.__ssProblemSink = body => sent.push(JSON.parse(body));
  window.__ssFlushProblems();
  assert.equal(sent.length, 5);
  assert.equal(sent[0].type, 'scriptProblem');
  listeners.unhandledrejection({ reason: { message: 'later' } });
  assert.equal(sent.at(-1).kind, 'promise');
});

test('a rejected value only tells its kind; an Error tells its name and message', () => {
  const posted = [];
  const { listeners } = load(appSource, { chrome: { webview: { postMessage: m => posted.push(JSON.parse(m.slice('ss-script-problem:'.length))) } } });
  listeners.unhandledrejection({ reason: new TypeError('broke') });
  listeners.unhandledrejection({ reason: 'a secret string' });
  listeners.unhandledrejection({ reason: { message: 'chat text' } });
  assert.deepEqual(posted.map(p => p.message), ['TypeError: broke', 'string', 'object']);

  const { window, listeners: overlay } = load(overlaySource);
  const sent = [];
  window.__ssProblemSink = body => sent.push(JSON.parse(body));
  overlay.unhandledrejection({ reason: 'a secret string' });
  overlay.unhandledrejection({ reason: new RangeError('far') });
  assert.deepEqual(sent.map(p => p.message), ['string', 'RangeError: far']);
});

test('the overlay keeps problems while its connection is down and sends them on the next one', () => {
  const sockets = [];
  class FakeSocket {
    constructor() { this.sent = []; this.readyState = 0; sockets.push(this); }
    send(text) { this.sent.push(JSON.parse(text)); }
    close() { }
  }
  FakeSocket.OPEN = 1;
  const timers = [];
  const listeners = {};
  const window = {
    addEventListener: (type, listener) => { listeners[type] = listener; },
    location: { search: '' },
    innerWidth: 1920,
    innerHeight: 1080,
    StreamStudioOverlay: { version: 'test', create: () => ({ handleMessage() { }, destroy() { } }) }
  };
  const context = {
    window, String, JSON, Error, Math, URLSearchParams, encodeURIComponent,
    WebSocket: FakeSocket,
    location: { protocol: 'http:', host: 'localhost', search: '' },
    document: { getElementById: () => ({}) }
  };
  context.setTimeout = window.setTimeout = (callback) => { timers.push(callback); return timers.length; };
  vm.createContext(context);
  vm.runInContext(overlaySource, context);
  vm.runInContext(bootSource, context);
  const problems = () => sockets.map(s => s.sent.filter(m => m.type === 'scriptProblem').map(m => m.message));

  sockets[0].readyState = 1;
  sockets[0].onopen();
  listeners.error({ message: 'first' });
  assert.deepEqual(problems(), [['first']]);

  sockets[0].readyState = 3;
  sockets[0].onclose();
  listeners.error({ message: 'while down' });
  assert.deepEqual(problems(), [['first']]);

  timers.shift()();
  sockets[1].readyState = 1;
  sockets[1].onopen();
  assert.deepEqual(problems(), [['first'], ['while down']]);
});
