import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

// The on-stream chat box's helpers, loaded the way the overlay page loads the script (no page needed for these).
const source = readFileSync(new URL('../../../src/StreamStudio.Overlay/wwwroot/overlay-renderer.js', import.meta.url), 'utf8');
const sandbox = { window: {} };
vm.runInNewContext(source, sandbox);
const { platformInfo, removesChat, keepRecent, badgeInfo, maxMessages } = sandbox.window.StreamStudioOverlay.chat;

const twitch = (id, userLogin, extra = {}) => ({ id, userLogin, platform: 'twitch', platformName: 'Twitch', platformLogo: 'platform-twitch.svg', ...extra });

test('every message shows its platform, with the logo served next to the overlay', () => {
  assert.deepEqual({ ...platformInfo(twitch('1', 'viewer'), '/overlay/assets/') },
    { slug: 'twitch', name: 'Twitch', logoUrl: '/overlay/assets/platform-twitch.svg' });
  assert.equal(platformInfo(twitch('1', 'viewer'), undefined).logoUrl, 'platform-twitch.svg');
});

test('messages from before platforms existed are Twitch chat, named in words', () => {
  assert.deepEqual({ ...platformInfo({ id: '1', userLogin: 'viewer' }, '/overlay/assets/') }, { slug: 'twitch', name: 'Twitch', logoUrl: null });
  assert.deepEqual({ ...platformInfo(null, '') }, { slug: 'twitch', name: 'Twitch', logoUrl: null });
});

test('a platform without a logo shows its name instead', () => {
  assert.deepEqual({ ...platformInfo({ platform: 'kick', platformName: 'Kick' }, '/overlay/assets/') }, { slug: 'kick', name: 'Kick', logoUrl: null });
  assert.equal(platformInfo({ platform: 'kick' }, '').name, 'kick');
});

test('only the overlay\'s own logo files are used', () => {
  for (const logo of ['../secrets.dat', 'https://example.com/platform-twitch.svg', 'platform-twitch.svg?x=1', 'platform-Twitch.svg', 'logo.png', 42]) {
    assert.equal(platformInfo(twitch('1', 'viewer', { platformLogo: logo }), '/overlay/assets/').logoUrl, null, String(logo));
  }

  assert.equal(platformInfo({ platform: 'Twitch"><img src=x>' }, '').slug, 'twitch');
});

test('a removal only touches messages from its own platform', () => {
  const kick = { id: 'm1', userLogin: 'viewer', platform: 'kick' };
  assert.equal(removesChat({ messageId: 'm1', platform: 'twitch' }, twitch('m1', 'viewer')), true);
  assert.equal(removesChat({ messageId: 'm1', platform: 'twitch' }, kick), false);
  assert.equal(removesChat({ all: true, platform: 'twitch' }, kick), false);
  assert.equal(removesChat({ all: true, platform: 'kick' }, kick), true);
  assert.equal(removesChat({ userLogin: 'viewer', platform: 'twitch' }, kick), false);
});

test('a deleted message, a timeout or ban, and a clear', () => {
  const message = twitch('m1', 'Some_Viewer');
  assert.equal(removesChat({ messageId: 'm1', platform: 'twitch' }, message), true);
  assert.equal(removesChat({ messageId: 'm2', platform: 'twitch' }, message), false);
  assert.equal(removesChat({ messageId: 'm2', userLogin: 'some_viewer', platform: 'twitch' }, message), false, 'a single deleted message is matched by its id');
  assert.equal(removesChat({ userLogin: 'some_viewer', platform: 'twitch' }, message), true);
  assert.equal(removesChat({ userLogin: 'other_viewer', platform: 'twitch' }, message), false);
  assert.equal(removesChat({ all: true, platform: 'twitch' }, message), true);
  assert.equal(removesChat({ platform: 'twitch' }, message), false);
});

test('removals from before platforms existed are Twitch removals', () => {
  assert.equal(removesChat({ messageId: 'm1' }, { id: 'm1', userLogin: 'viewer' }), true);
  assert.equal(removesChat({ all: true }, twitch('m1', 'viewer')), true);
  assert.equal(removesChat({ all: true }, { id: 'm1', platform: 'kick' }), false);
  assert.equal(removesChat(null, twitch('m1', 'viewer')), false);
  assert.equal(removesChat({ all: true }, null), false);
});

test('the chat box keeps only the newest messages', () => {
  assert.equal(maxMessages, 100);
  const few = [twitch('1', 'a'), twitch('2', 'b')];
  assert.equal(keepRecent(few), few);

  const many = Array.from({ length: 130 }, (_, i) => twitch(String(i), 'viewer'));
  const kept = keepRecent(many);
  assert.equal(kept.length, 100);
  assert.equal(kept[0].id, '30');
  assert.equal(kept[99].id, '129');
});

test('badges show as short words', () => {
  assert.deepEqual({ ...badgeInfo('broadcaster') }, { kind: 'streamer', label: 'STREAMER' });
  assert.deepEqual({ ...badgeInfo('Moderator') }, { kind: 'mod', label: 'MOD' });
  assert.deepEqual({ ...badgeInfo('vip') }, { kind: 'vip', label: 'VIP' });
  assert.deepEqual({ ...badgeInfo('subscriber') }, { kind: 'sub', label: 'SUB' });
  assert.deepEqual({ ...badgeInfo('founder') }, { kind: 'sub', label: 'SUB' });
  assert.equal(badgeInfo('glhf-pledge'), null);
  assert.equal(badgeInfo(null), null);
});
