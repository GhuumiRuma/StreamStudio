import test from 'node:test';
import assert from 'node:assert/strict';
import { shouldHandle, commandFor, attach, detach } from '../../../src/StreamStudio.App/wwwroot/js/item-shortcuts.js';

// A tiny element: matches a fixed list of selectors and says which item it sits in.
function el(selectors, itemOf = () => null) {
  return {
    matches(sel) { return sel.split(',').some(s => selectors.includes(s.trim())); },
    closest(sel) {
      if (sel.includes('[data-item-id]') && !sel.includes(',')) { return itemOf(); }
      return this.matches(sel) ? this : null;
    },
  };
}
const key = (origin, extra = {}) => ({ key: 'Delete', defaultPrevented: false, repeat: false, target: origin, composedPath: () => [origin], ...extra });

test('the card itself gets its shortcuts', () => {
  const card = el(['[data-item-id]']);
  assert.equal(shouldHandle(key(card), card), true);
});

test('the three-dots button of the card gets them too', () => {
  const card = el(['[data-item-id]']);
  const button = el(['.ss-item-menu-button'], () => card);
  assert.equal(shouldHandle(key(button), card), true);
});

test('a shortcut recorder inside the card keeps its keys', () => {
  const card = el(['[data-item-id]']);
  const recorder = el(['button'], () => card);
  assert.equal(shouldHandle(key(recorder), card), false);
});

test('an input inside a shadow root keeps its keys', () => {
  const card = el(['[data-item-id]']);
  const input = el(['input'], () => card);
  const e = key(card, { composedPath: () => [input, card] });
  assert.equal(shouldHandle(e, card), false);
});

test('a held key does nothing', () => {
  const card = el(['[data-item-id]']);
  assert.equal(shouldHandle(key(card, { repeat: true }), card), false);
});

test('a row inside the card (a nested item) is not the card', () => {
  const card = el(['[data-item-id]']);
  const row = el(['[data-item-id]']);
  assert.equal(shouldHandle(key(row), card), false);
});

test('keys map to commands', () => {
  assert.equal(commandFor({ key: 'F2' }), 'rename');
  assert.equal(commandFor({ key: 'd', ctrlKey: true }), 'duplicate');
  assert.equal(commandFor({ key: 'Delete' }), 'delete');
  assert.equal(commandFor({ key: 'ArrowUp', altKey: true }), 'moveUp');
  assert.equal(commandFor({ key: 'ArrowUp' }), null);
});

test('attach marks the item as having live keys, and detach takes the mark off', () => {
  const marks = new Set();
  const item = { addEventListener() {}, removeEventListener() {}, setAttribute: (n) => marks.add(n), removeAttribute: (n) => marks.delete(n), hasAttribute: (n) => marks.has(n) };
  const button = { closest: (sel) => (sel === '[data-item-id]' ? item : null) };
  attach(button, { invokeMethodAsync() {} });
  assert.equal(item.hasAttribute('data-item-keys'), true);
  detach(button);
  assert.equal(item.hasAttribute('data-item-keys'), false);
});
