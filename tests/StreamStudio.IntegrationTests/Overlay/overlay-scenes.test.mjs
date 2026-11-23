import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

// The scene rules and social media bar helpers, loaded the way the overlay page loads the script (no page needed).
const source = readFileSync(new URL('../../../src/StreamStudio.Overlay/wwwroot/overlay-renderer.js', import.meta.url), 'utf8');
const sandbox = { window: {} };
vm.runInNewContext(source, sandbox);
const { shownInScene, introEnd, withScene, socialsFor, readableOn } = sandbox.window.StreamStudioOverlay.scenes;

// Arrays made inside the script's sandbox have another Array, so they are copied out before they are compared.
const ids = (list) => Array.from(list, (account) => account.id);

const accounts = [
  { id: 'tw', network: 'twitch', name: 'Twitch', color: '#9146FF', icon: 'platform-twitch.svg', label: 'sample_channel' },
  { id: 'yt', network: 'youtube', name: 'YouTube', color: '#FF0000', icon: null, label: '@sample' },
  { id: 'ig', network: 'instagram', name: 'Instagram', color: '#E4405F', icon: null, label: '@sample' }
];

test('a text without a list of scenes is on every scene, and one with a list only on those scenes', () => {
  assert.equal(shownInScene(undefined, 'Game'), true);
  assert.equal(shownInScene(null, 'Game'), true);
  assert.equal(shownInScene(null, null), true);
  assert.equal(shownInScene(['Game', 'Chat'], 'Chat'), true);
  assert.equal(shownInScene(['Game'], 'Break'), false);
  assert.equal(shownInScene(['Game'], 'game'), false);
  assert.equal(shownInScene([], 'Game'), false);
});

test('a text kept to some scenes stays off the stream until the live scene is known', () => {
  assert.equal(shownInScene(['Game'], null), false);
  assert.equal(shownInScene(['Game'], undefined), false);
  assert.equal(shownInScene(['Game'], ''), false);
  assert.equal(shownInScene([], null), false);
});

test('a scene intro ends its seconds after its scene went live', () => {
  assert.equal(introEnd(5, 1000), 6000);
  assert.equal(introEnd(1, 0), 1000);
});

test('a text with no intro, or a scene with no known start, has no intro to end', () => {
  assert.equal(introEnd(0, 1000), null);
  assert.equal(introEnd(-3, 1000), null);
  assert.equal(introEnd(undefined, 1000), null);
  assert.equal(introEnd(null, 1000), null);
  assert.equal(introEnd(5, null), null);
  assert.equal(introEnd(5, undefined), null);
  assert.equal(introEnd(5, '1000'), null);
});

test('{scene} becomes the name of the scene on air, whatever its case', () => {
  assert.equal(withScene('Now: {scene}', 'Game'), 'Now: Game');
  assert.equal(withScene('{Scene} and {SCENE}', 'Chat'), 'Chat and Chat');
  assert.equal(withScene('No name here', 'Game'), 'No name here');
});

test('{scene} reads "Scene" while no scene is known, and a scene name is never read as a pattern', () => {
  assert.equal(withScene('{scene}', null), 'Scene');
  assert.equal(withScene('{scene}', undefined), 'Scene');
  assert.equal(withScene('{scene}', ''), 'Scene');
  assert.equal(withScene('{scene}!', 'Q&A $& $1'), 'Q&A $& $1!');
});

test('words that are missing are empty, and other values are read as words', () => {
  assert.equal(withScene(undefined, 'Game'), '');
  assert.equal(withScene(null, 'Game'), '');
  assert.equal(withScene(42, 'Game'), '42');
});

test('a social media bar shows every account the app sent, or only the ones it names, in the app\'s order', () => {
  assert.deepEqual(ids(socialsFor(accounts, undefined)), ['tw', 'yt', 'ig']);
  assert.deepEqual(ids(socialsFor(accounts, null)), ['tw', 'yt', 'ig']);
  assert.deepEqual(ids(socialsFor(accounts, ['ig', 'tw'])), ['tw', 'ig']);
  assert.deepEqual(ids(socialsFor(accounts, [])), []);
  assert.deepEqual(ids(socialsFor(accounts, ['gone'])), []);
});

test('an account with nothing to show, or a gap in the list, is left out of a social media bar', () => {
  const messy = [null, { id: 'a', label: '' }, { id: 'b' }, { id: 'c', label: 12 }, accounts[0], undefined];
  assert.deepEqual(ids(socialsFor(messy, undefined)), ['tw']);
  assert.equal(socialsFor([], null).length, 0);
});

test('words on a network\'s colour are dark on a light colour and white on a dark one', () => {
  assert.equal(readableOn('#FFFFFF'), '#111');
  assert.equal(readableOn('#53FC18'), '#111');
  assert.equal(readableOn('#A78BFA'), '#111');
  assert.equal(readableOn('#000000'), '#fff');
  assert.equal(readableOn('#FF0000'), '#fff');
  assert.equal(readableOn('#9146FF'), '#fff');
});
