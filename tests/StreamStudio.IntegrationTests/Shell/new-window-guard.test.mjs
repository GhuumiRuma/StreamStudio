import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

// The page's script for links that ask for a new window, loaded the way the app's page loads it. The page is sandboxed so
// the browser refuses new windows; this script opens such a link in this window instead, where the app checks the address.
// It only covers the page's own links and window.open. Forms, frames and other windows' open() are stopped by the sandbox
// and by the window itself (the opt-in NewWindowGuardE2ETests try each of them in the real app).
const source = readFileSync(new URL('../../../src/StreamStudio.App/wwwroot/js/new-window-guard.js', import.meta.url), 'utf8');

class FakeElement {
  constructor(tag, attributes = {}) {
    this.tag = tag;
    this.attributes = attributes;
  }

  matches() { return (this.tag === 'a' || this.tag === 'area') && this.attributes.href !== undefined; }
  getAttribute(name) { return this.attributes[name] ?? null; }
}

const link = (attributes) => new FakeElement('a', attributes);

function loadPage({ baseTarget } = {}) {
  const listeners = {};
  const opened = [];
  const sandbox = {
    URL,
    Element: FakeElement,
    window: {},
    location: { assign: address => opened.push(address) },
    document: {
      baseURI: 'https://0.0.0.1/',
      addEventListener: (type, listener, capture) => { listeners[type] = { listener, capture }; },
      querySelector: () => baseTarget === undefined ? null : new FakeElement('base', { target: baseTarget })
    }
  };
  vm.runInNewContext(source, sandbox);

  // The click lands on something inside the link, as it does on the page.
  const activate = (type, target, extra = {}) => {
    const event = {
      type, button: 0, ctrlKey: false, shiftKey: false, metaKey: false, prevented: false, ...extra,
      composedPath: () => [new FakeElement('span'), target, {}],
      preventDefault() { this.prevented = true; }
    };
    listeners[type].listener(event);
    return event;
  };

  return { sandbox, listeners, opened, activate };
}

test('the guard listens first, for clicks and for middle-clicks', () => {
  const { listeners } = loadPage();
  assert.equal(listeners.click.capture, true);
  assert.equal(listeners.auxclick.capture, true);
});

test('a plain link meant for this window is left to the app', () => {
  for (const target of [undefined, '', '_self', '_SELF', '_top', '_parent']) {
    const { opened, activate } = loadPage();
    const event = activate('click', link({ href: '/about', ...(target === undefined ? {} : { target }) }));
    assert.equal(event.prevented, false, `target ${target}`);
    assert.deepEqual(opened, []);
  }
});

test('a link meant for a new window opens here instead, where the address is checked', () => {
  for (const [href, expected] of [['/about', 'https://0.0.0.1/about'], ['https://example.com/x', 'https://example.com/x'], ['other:thing', 'other:thing']]) {
    const { opened, activate } = loadPage();
    const event = activate('click', link({ href, target: '_blank' }));
    assert.equal(event.prevented, true, href);
    assert.deepEqual(opened, [expected]);
  }
});

test('a name that is not one of the window keywords counts as a new window', () => {
  for (const target of [' _self', 'elsewhere']) {
    const { opened, activate } = loadPage();
    assert.equal(activate('click', link({ href: '/about', target })).prevented, true, `target "${target}"`);
    assert.deepEqual(opened, ['https://0.0.0.1/about']);
  }
});

test('control, shift and meta clicks and middle-clicks ask for a new window too', () => {
  const cases = [['click', { ctrlKey: true }], ['click', { shiftKey: true }], ['click', { metaKey: true }], ['auxclick', { button: 1 }]];
  for (const [type, extra] of cases) {
    const { opened, activate } = loadPage();
    assert.equal(activate(type, link({ href: '/about' }), extra).prevented, true, `${type} ${JSON.stringify(extra)}`);
    assert.deepEqual(opened, ['https://0.0.0.1/about']);
  }
});

test('other buttons are left alone, so the right-click menu keeps working', () => {
  const { opened, activate } = loadPage();
  assert.equal(activate('auxclick', link({ href: '/about' }), { button: 2 }).prevented, false);
  assert.deepEqual(opened, []);
});

test('a page-wide new-window target applies to links without their own', () => {
  const { opened, activate } = loadPage({ baseTarget: '_blank' });
  assert.equal(activate('click', link({ href: '/about' })).prevented, true);
  assert.deepEqual(opened, ['https://0.0.0.1/about']);

  const own = loadPage({ baseTarget: '_blank' });
  assert.equal(own.activate('click', link({ href: '/about', target: '_self' })).prevented, false);
  assert.deepEqual(own.opened, []);
});

test('a click that is not on a link is ignored', () => {
  const { opened, activate } = loadPage();
  assert.equal(activate('click', new FakeElement('button'), { ctrlKey: true }).prevented, false);
  assert.equal(activate('click', link({ target: '_blank' })).prevented, false);
  assert.deepEqual(opened, []);
});

test('window.open opens the address in this window and hands nothing back', () => {
  const { sandbox, opened } = loadPage();
  assert.equal(sandbox.window.open('https://example.com/x'), null);
  assert.equal(sandbox.window.open('/about', '_blank', 'popup'), null);
  assert.equal(sandbox.window.open(), null);
  assert.deepEqual(opened, ['https://example.com/x', 'https://0.0.0.1/about']);
});

test('a script address is never run', () => {
  for (const href of ['javascript:alert(1)', 'JavaScript:alert(1)', 'data:text/html,<script>alert(1)</script>', 'vbscript:msgbox(1)']) {
    const { sandbox, opened, activate } = loadPage();
    assert.equal(activate('click', link({ href, target: '_blank' })).prevented, true, href);
    sandbox.window.open(href);
    assert.deepEqual(opened, [], href);
  }
});
