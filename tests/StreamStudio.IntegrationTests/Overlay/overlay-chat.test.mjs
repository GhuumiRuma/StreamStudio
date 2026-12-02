import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import vm from 'node:vm';

// The on-stream chat box's helpers, loaded the way the overlay page loads the script (no page needed for these).
const source = readFileSync(new URL('../../../src/StreamStudio.Overlay/wwwroot/overlay-renderer.js', import.meta.url), 'utf8');
const sandbox = { window: {} };
vm.runInNewContext(source, sandbox);
const { platformInfo, emoteUrl, removesChat, keepRecent, badgeInfo, maxMessages } = sandbox.window.StreamStudioOverlay.chat;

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

test('emote pictures only come from the platforms\' picture servers', () => {
  const twitchEmote = 'https://static-cdn.jtvnw.net/emoticons/v2/25/default/dark/2.0';
  assert.equal(emoteUrl(twitchEmote), twitchEmote);
  for (const url of ['javascript:alert(1)', 'data:image/svg+xml,<svg/onload=alert(1)>', 'http://static-cdn.jtvnw.net/e.png',
    'https://static-cdn.jtvnw.net.example.com/e.png', 'https://example.com/https://static-cdn.jtvnw.net/', '//static-cdn.jtvnw.net/e.png', '', null, 42]) {
    assert.equal(emoteUrl(url), null, String(url));
  }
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

// Just enough of a page for the chat box: elements, text, classes and data attributes.
function fakeDocument() {
  class Node {
    constructor() { this.childNodes = []; this.parentNode = null; }
    get firstChild() { return this.childNodes[0] || null; }
    get firstElementChild() { return this.childNodes.find(n => n.tagName) || null; }
    appendChild(node) { return this.insertBefore(node, null); }
    insertBefore(node, ref) {
      if (node.parentNode) { node.parentNode.removeChild(node); }
      this.childNodes.splice(ref ? this.childNodes.indexOf(ref) : this.childNodes.length, 0, node);
      node.parentNode = this;
      return node;
    }
    removeChild(node) { this.childNodes.splice(this.childNodes.indexOf(node), 1); node.parentNode = null; return node; }
    replaceChild(node, old) { this.insertBefore(node, old); return this.removeChild(old); }
    get textContent() { return this.childNodes.map(n => n.textContent).join(''); }
    set textContent(value) {
      for (const n of this.childNodes) { n.parentNode = null; }
      this.childNodes = [];
      if (value !== '') { this.appendChild(new Text(String(value))); }
    }
  }
  class Text extends Node {
    constructor(data) { super(); this.data = data; }
    get textContent() { return this.data; }
  }
  class Element extends Node {
    constructor(tag) {
      super();
      this.tagName = tag.toUpperCase();
      this.className = '';
      this.dataset = {};
      this.style = {};
      this.clientWidth = 1920;
      this.clientHeight = 1080;
      const names = () => this.className.split(' ').filter(Boolean);
      this.classList = {
        add: (...add) => { this.className = [...new Set([...names(), ...add])].join(' '); },
        remove: (...remove) => { this.className = names().filter(c => !remove.includes(c)).join(' '); },
        toggle: (name, on) => { if (on) { this.classList.add(name); } else { this.classList.remove(name); } return on; },
        contains: name => names().includes(name),
      };
    }
  }
  const serialize = n => n.tagName
    ? `<${n.tagName} class="${n.className}" ${JSON.stringify(n.dataset)}>${n.childNodes.map(serialize).join('')}</${n.tagName}>`
    : n.data;
  return { createElement: tag => new Element(tag), createElementNS: (_, tag) => new Element(tag), createTextNode: data => new Text(data), serialize };
}

function overlayPage() {
  const document = fakeDocument();
  const window = { addEventListener() { }, setInterval() { return 1; }, setTimeout() { return 1; }, clearInterval() { } };
  vm.runInNewContext(source, { window, document });
  const root = document.createElement('div');
  const renderer = window.StreamStudioOverlay.create(root, { assetBaseUrl: '/overlay/assets/' });
  const box = root.firstChild.firstChild.childNodes.find(n => n.classList.contains('ss-chat-layer'));
  const send = message => renderer.handleMessage(JSON.stringify(message));
  return {
    box,
    html: () => box.childNodes.map(document.serialize).join(''),
    ids: () => box.childNodes.map(row => row.dataset.messageId),
    state: (chat = {}) => send({ type: 'state', state: { chat: { enabled: true, visible: true, maxMessages: 3, ...chat } } }),
    chat: (id, extra = {}) => send({ type: 'chat', message: twitch(id, 'viewer', { timestamp: new Date().toISOString(), fragments: [{ text: 'hi ' + id }], ...extra }) }),
    remove: deletion => send({ type: 'chatDelete', deletion: { platform: 'twitch', ...deletion } }),
    history: messages => send({ type: 'chatHistory', messages }),
  };
}

test('a new chat message adds only its own row, and the oldest rows go past the box\'s limit', () => {
  const page = overlayPage();
  page.state();
  for (const id of ['1', '2', '3']) { page.chat(id); }
  const [, two, three] = page.box.childNodes;
  page.chat('4');
  assert.deepEqual(page.ids(), ['2', '3', '4']);
  assert.equal(page.box.childNodes[0], two, 'the rows already shown stay as they are');
  assert.equal(page.box.childNodes[1], three);
});

test('a removal takes out only its rows, older messages fit back in, and the box matches one drawn from scratch', () => {
  const page = overlayPage();
  const timestamp = new Date().toISOString();
  page.state();
  for (const id of ['1', '2', '3', '4', '5']) { page.chat(id, { timestamp, ...(id === '4' ? { userLogin: 'spammer' } : {}) }); }
  const [three, , five] = page.box.childNodes;
  page.remove({ userLogin: 'Spammer' });
  assert.deepEqual(page.ids(), ['2', '3', '5']);
  assert.equal(page.box.childNodes[1], three);
  assert.equal(page.box.childNodes[2], five);

  page.remove({ all: true, platform: 'kick' });
  assert.deepEqual(page.ids(), ['2', '3', '5'], 'a clear on another platform changes nothing');

  const fresh = overlayPage();
  fresh.state();
  fresh.history(['1', '2', '3', '5'].map(id => twitch(id, 'viewer', { timestamp, fragments: [{ text: 'hi ' + id }] })));
  assert.equal(page.html(), fresh.html());
});

test('a message already past the fade time comes in faded instead of showing first', () => {
  const page = overlayPage();
  page.state({ fadeAfterSeconds: 30 });
  page.chat('old', { timestamp: new Date(Date.now() - 60_000).toISOString() });
  page.chat('new');
  assert.deepEqual(page.box.childNodes.map(row => row.classList.contains('ss-chat-faded')), [true, false]);

  page.chat('later');
  page.state({ fadeAfterSeconds: 30 });
  assert.equal(page.box.childNodes[0].classList.contains('ss-chat-faded'), true, 'other messages and unchanged settings keep it faded');
});

test('an emote from elsewhere shows as its words instead of a picture', () => {
  const page = overlayPage();
  page.state();
  const fragments = [{ text: 'Kappa', emoteUrl: 'https://static-cdn.jtvnw.net/emoticons/v2/25/default/dark/2.0' }, { text: 'Bad', emoteUrl: 'javascript:alert(1)' }];
  page.chat('1', { fragments });
  const body = page.box.childNodes[0].childNodes.find(n => n.className === 'ss-chat-body');
  assert.equal(body.childNodes[0].tagName, 'IMG');
  assert.equal(body.childNodes[0].src, fragments[0].emoteUrl);
  assert.equal(body.childNodes[1].tagName, undefined);
  assert.equal(body.childNodes[1].textContent, 'Bad');
});

test('the chat box is only drawn again when its settings change', () => {
  const page = overlayPage();
  page.state();
  page.chat('1');
  page.chat('2');
  const rows = [...page.box.childNodes];
  page.state();
  assert.ok(page.box.childNodes.length === 2 && page.box.childNodes.every((row, i) => row === rows[i]), 'the same settings keep the same rows');

  page.state({ maxMessages: 1, showBadges: false });
  assert.deepEqual(page.ids(), ['2']);
  assert.notEqual(page.box.childNodes[0], rows[1]);

  page.state({ maxMessages: 1, showBadges: false, enabled: false });
  assert.deepEqual(page.ids(), []);
  page.chat('3');
  assert.deepEqual(page.ids(), [], 'a chat box that is off stays empty');
});
