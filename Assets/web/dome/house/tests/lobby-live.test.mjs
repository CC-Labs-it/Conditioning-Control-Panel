// Lane LOBBY2 (VR first, owner go 2026-12-10): the account's live bridge on the intent poll (remote.js onBridge), the
// flat page's one Enter press with no send from the PC (house/bridgeDoor.js live, lobbyView with live), and a Session or
// Play picked inside VR using the bridge (core/bridge.js ensure, core/webhost.js cutRoutes ready). Fake fetches, fake
// timers and a tiny fake DOM only: nothing here touches the network.
import test from 'node:test';
import assert from 'node:assert/strict';
import { lobbyView, installBridgeDoor, wantsBridge, BRIDGE_COPY, LOBBY } from '../bridgeDoor.js';
import { createRemote, readIntent, readLiveBridge, REMOTE } from '../remote.js';
import { createBridge } from '../../core/bridge.js';
import { cutRoutes } from '../../core/webhost.js';
import { memStore, fakeXr } from './fakes.mjs';

const TOKEN = 'L'.repeat(43);
const PC = 'https://192.168.1.50:47820/';
const LIVE = { url: PC, token: TOKEN };
const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body, headers: { get: () => null } });
const tick = async (n = 4) => { for (let i = 0; i < n; i++) await new Promise((r) => setTimeout(r, 0)); };
const QUEST = { id: 'quest', engine: 'chromium', pc: false };
const PLAY = readIntent({ id: 'abc12345', mode: 'play', track: '107110', title: 'Pink haze', difficulty: 'medium', gentle: false, bridge: LIVE });

// ---- the pure view, no pick ----
test('no pick, no CCP app running: one plain line, Drift enters; nothing before the first answer', () => {
  assert.deepEqual(lobbyView({ live: 'unknown' }), { line: null, card: null, gate: 'enter' });
  assert.deepEqual(lobbyView({ live: 'none' }), { line: BRIDGE_COPY.none, card: null, gate: 'enter' });
  assert.deepEqual(lobbyView({ live: 'none', bridge: 'on' }), { line: BRIDGE_COPY.home, card: null, gate: 'enter' }, 'an older CCP app, still answering');
  assert.deepEqual(lobbyView({ base: 'kit', live: 'known', bridge: 'paired', perm: 'prompt' }), { line: null, card: null, gate: 'enter' }, 'the kit as ever');
  assert.equal(wantsBridge(null, 'site', 'known'), true);
  assert.equal(wantsBridge(null, 'site', 'none'), false);
  assert.equal(wantsBridge({ mode: 'drift' }, 'site', 'known'), false, 'a Drift pick needs nothing from the PC');
  assert.equal(wantsBridge(null, 'kit', 'known'), false);
});

test('no pick, the CCP app runs: one Enter press, the one-time cards first, then the doors', () => {
  const k = { live: 'known' };
  assert.deepEqual(lobbyView({ ...k, bridge: 'paired', perm: 'prompt' }), { line: BRIDGE_COPY.found, card: null, gate: 'ask' });
  assert.deepEqual(lobbyView({ ...k, bridge: 'unreached', perm: 'unknown' }), { line: BRIDGE_COPY.found, card: null, gate: 'connect' }, 'no question here: the press fetches');
  assert.deepEqual(lobbyView({ ...k, bridge: 'unreached', perm: 'granted', asked: true }), { line: BRIDGE_COPY.found, card: null, gate: 'connect' }, 'the certificate is a normal step');
  assert.equal(lobbyView({ ...k, bridge: 'paired', perm: 'prompt', step: 'ask', browser: QUEST }).card.id, 'ask');
  assert.equal(lobbyView({ ...k, bridge: 'unreached', perm: 'granted', step: 'cert', browser: QUEST }).card.id, 'cert');
  assert.deepEqual(lobbyView({ ...k, bridge: 'on' }), { line: BRIDGE_COPY.home, card: null, gate: 'enter' });
  assert.deepEqual(lobbyView({ ...k, bridge: 'trying' }), { line: BRIDGE_COPY.trying, card: null, gate: 'wait' });
});

test('no pick, a real failure: its own line, and the press still goes into VR (Drift works without the CCP app)', () => {
  const k = { live: 'known', asked: true };
  assert.deepEqual(lobbyView({ ...k, bridge: 'unreached', perm: 'granted', trusted: true }), { line: BRIDGE_COPY.lostHome, card: null, gate: 'enter' });
  assert.deepEqual(lobbyView({ ...k, bridge: 'unreached', perm: 'denied' }), { line: BRIDGE_COPY.deniedHome, card: null, gate: 'enter' });
  assert.equal(lobbyView({ ...k, bridge: 'wrong' }).gate, 'enter');
  assert.equal(lobbyView({ ...k, bridge: 'refused' }).gate, 'enter', 'the app restarted: the poll brings its new address');
  // a pick keeps lane HSUX's rules
  assert.equal(lobbyView({ ...k, pick: PLAY, bridge: 'unreached', perm: 'granted', trusted: true }).line, BRIDGE_COPY.lost);
  assert.equal(lobbyView({ ...k, pick: PLAY, bridge: 'on' }).line, BRIDGE_COPY.ready);
});

test('the new words: no em-dash, en-dash or exclamation mark, the CCP app named, never "it" for the app', () => {
  for (const k of ['none', 'found', 'home', 'lostHome', 'deniedHome']) {
    const line = BRIDGE_COPY[k];
    assert.ok(!/[–—!]/.test(line), line);
    assert.ok(/CCP app/.test(line), line);
    assert.ok(!/without it\b/.test(line), 'names the thing: ' + line);
  }
});

// ---- the intent poll carries the live bridge ----
function timers() {
  const q = [];
  return {
    q,
    setTimer: (fn, ms) => { const h = { fn, ms }; q.push(h); return h; },
    clearTimer: (h) => { const i = q.indexOf(h); if (i >= 0) q.splice(i, 1); },
    async poll() { const i = q.findIndex((h) => h.ms !== REMOTE.beatMs); const h = q.splice(i, 1)[0]; await h.fn(); await tick(1); },
  };
}
function remoteRig(answers) {
  const t = timers();
  const heard = [], intents = [];
  const fetchFn = async (url) => {
    if (url.startsWith('/api/vr/headset')) return res(200, { ok: true });
    const a = answers.shift();
    return a || res(200, { intent: null });
  };
  const r = createRemote({ fetchFn, storage: memStore(), setTimer: t.setTimer, clearTimer: t.clearTimer, onIntent: (it) => intents.push(it.id),
    onBridge: (br, o) => heard.push([br, o]) });
  return { r, t, heard, intents };
}

test('the poll tells the live bridge on the first answer and on each change, before the intent of that answer', async () => {
  const other = { url: 'https://192.168.1.51:47820/', token: TOKEN };
  const x = remoteRig([res(200, { intent: null, bridge: null }), res(200, { intent: null, bridge: null }), res(200, { intent: null, bridge: LIVE }),
    res(200, { intent: { id: 'i1', mode: 'play', track: '1', gentle: false }, bridge: LIVE }), res(200, { intent: null, bridge: other }), res(200, { intent: null, bridge: null })]);
  x.r.start();
  for (let i = 0; i < 6; i++) await x.t.poll();
  assert.deepEqual(x.heard.map(([b, o]) => [b && b.url, o.first]), [[null, true], [PC, false], ['https://192.168.1.51:47820/', false], [null, false]]);
  assert.deepEqual(x.intents, ['i1']);
  assert.equal(x.r.stats().live, 'none');
  assert.equal(x.r.stats().lives, 4);
});

test('an answer without the field (an older website) says nothing; dead routes say null with the reason', async () => {
  const x = remoteRig([res(200, { intent: null }), res(404, { error: 'nope' })]);
  x.r.start();
  await x.t.poll();
  assert.equal(x.heard.length, 0);
  assert.equal(x.r.stats().live, null);
  await x.t.poll();
  assert.deepEqual(x.heard, [[null, { first: false, dead: 'no-routes' }]]);
  assert.equal(readLiveBridge({ url: PC, token: 5 }), null);
  assert.equal(readLiveBridge('x'), null);
  assert.deepEqual(readLiveBridge({ url: PC, token: TOKEN, extra: 1 }), LIVE);
});

// ---- the flat page, driven as a player would ----
function fakeDoc() {
  const byId = new Map();
  const capture = [];
  const el = (tag) => {
    const e = { tag, id: '', hidden: false, style: {}, textContent: '', children: [], ls: {}, attrs: {},
      setAttribute(k, v) { this.attrs[k] = v; }, addEventListener(k, fn) { (this.ls[k] = this.ls[k] || []).push(fn); },
      appendChild(c) { this.children.push(c); c.parentNode = this; if (c.id) byId.set(c.id, c); },
      replaceChildren(...cs) { this.children = []; for (const c of cs) this.appendChild(c); },
      removeChild(c) { this.children = this.children.filter((x) => x !== c); },
      click() { for (const fn of this.ls.click || []) fn({ stopPropagation() {} }); } };
    return e;
  };
  const body = el('body');
  const enter = el('button'); enter.id = 'enter-vr'; enter.textContent = 'Enter VR'; body.appendChild(enter);
  const find = (id) => byId.get(id) || (function f(n) { for (const c of n.children) { if (c.id === id) return c; const g = f(c); if (g) return g; } return null; })(body);
  return { body, createElement: el, getElementById: find,
    addEventListener(k, fn, cap) { if (k === 'click' && cap) capture.push(fn); },
    removeEventListener(k, fn) { const i = capture.indexOf(fn); if (i >= 0) capture.splice(i, 1); },
    pressEnter() { let stopped = false; const ev = { target: enter, stopImmediatePropagation() { stopped = true; }, preventDefault() {} };
      for (const fn of capture) fn(ev); return !stopped; } };
}
const lineOf = (doc) => doc.getElementById('bridge-door').children[0].textContent;
const cardShown = (doc) => !doc.getElementById('bridge-card').hidden;

function rig({ perm = 'prompt', answer = () => { throw new TypeError('Failed to fetch'); }, storage = memStore() } = {}) {
  const doc = fakeDoc();
  const xr = fakeXr(); xr.presenting = false;
  const state = { perm, answer, urls: [], went: [], pick: null };
  const bridge = createBridge({ fetchFn: async (u) => { state.urls.push(u); return state.answer(); }, storage,
    permissions: { query: async () => ({ state: state.perm }) } });
  const loc = { origin: 'https://app.cclabs.app', pathname: '/dome-vr/dome/house/index.html', search: '?host=web', hash: '' };
  const door = installBridgeDoor({ bridge, base: 'site', xr, doc, loc, nav: (u) => state.went.push(u), storage, pick: () => state.pick, win: null, browser: QUEST });
  return { doc, xr, bridge, door, state, storage };
}

test('first time, no send from the PC: the live bridge, Enter, Allow, the certificate trip, back, Enter lands at the doors', async () => {
  const r = rig();
  await r.door.live(LIVE);
  assert.equal(r.state.urls.length, 0, 'nothing fetched before a press while the permission is a question');
  assert.equal(lineOf(r.doc), BRIDGE_COPY.found);
  assert.equal(r.doc.pressEnter(), false, 'press 1: the Allow card');
  assert.equal(cardShown(r.doc), true);
  r.doc.getElementById('bridge-card-go').click();
  assert.equal(r.state.urls.length, 1, 'press 2: the fetch inside the press');
  r.state.perm = 'granted';
  await tick();
  assert.equal(r.door.state().step, 'cert');
  r.doc.getElementById('bridge-card-go').click();
  assert.equal(r.state.went.length, 1, 'press 3: the PC page that accepts the certificate');
  assert.ok(r.state.went[0].startsWith(PC + '__bridge/accept?return='));
  assert.equal(r.storage.getItem(LOBBY.pickKey), null, 'no pick to keep for the trip');

  // back by itself (?bridgeok=1): the stored pairing connects at boot, the poll's live bridge is the same one
  const back = rig({ perm: 'granted', storage: r.storage, answer: () => res(200, { app: 'ccp', version: '7.5.0' }) });
  back.bridge.restore();
  back.door.returned();
  await back.bridge.connect();
  await back.door.live(LIVE);
  assert.equal(back.bridge.state, 'on');
  assert.equal(back.bridge.from, 'live', 'the stored pairing is the PC\'s live one now');
  assert.equal(lineOf(back.doc), BRIDGE_COPY.home);
  assert.equal(back.doc.pressEnter(), true, 'press 4 enters VR, at the doors');
});

test('returning: the live bridge connects quietly before the press, and the one press enters VR', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  const r = rig({ perm: 'granted', storage, answer: () => res(200, { app: 'ccp' }) });
  await r.door.live(LIVE);
  assert.equal(r.state.urls.length, 1, 'the quiet check ran when the live bridge arrived');
  assert.equal(lineOf(r.doc), BRIDGE_COPY.home);
  assert.equal(r.doc.pressEnter(), true);
  assert.equal(cardShown(r.doc), false);
});

test('returning, the PC not answering: the line says so and Enter still goes into VR for Drift', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  const r = rig({ perm: 'granted', storage });
  await r.door.live(LIVE);
  assert.equal(r.bridge.state, 'unreached');
  assert.equal(lineOf(r.doc), BRIDGE_COPY.lostHome);
  assert.equal(r.doc.pressEnter(), true);
});

test('a stale connection after a restart can repeat setup without clearing site data', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  const r = rig({ perm: 'granted', storage });
  await r.door.live(LIVE);
  const retry = r.doc.getElementById('bridge-reconnect');
  assert.equal(retry.hidden, false);
  retry.click();
  await tick();
  assert.equal(r.door.state().step, 'cert');
  assert.equal(r.state.went.length, 0);
  assert.equal(retry.hidden, true);
  r.state.answer = () => res(200, { app: 'ccp' });
  await r.door.back();
  assert.equal(lineOf(r.doc), BRIDGE_COPY.home);
  assert.equal(retry.hidden, true);
});

test('a new live pairing clears the previous certificate prompt without a back press', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  const r = rig({ perm: 'granted', storage });
  await r.door.live(LIVE);
  r.doc.getElementById('bridge-reconnect').click();
  await tick();
  assert.equal(r.door.state().step, 'cert');
  r.state.answer = () => res(200, { app: 'ccp' });
  await r.door.live({ ...LIVE, token: 'M'.repeat(43) });
  assert.equal(r.door.state().step, null);
  assert.equal(lineOf(r.doc), BRIDGE_COPY.home);
  assert.notEqual(r.doc.getElementById('enter-vr').style.visibility, 'hidden');
});

test('a denied permission never offers a stale connection retry', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  const r = rig({ perm: 'denied', storage });
  await r.door.live(LIVE);
  const retry = r.doc.getElementById('bridge-reconnect');
  assert.equal(retry.hidden, true);
  retry.click();
  assert.equal(r.state.urls.length, 0);
});

test('the CCP app stops (no live bridge any more): the live pairing is let go, a pick\'s own pairing stays', async () => {
  const r = rig({ perm: 'granted', answer: () => res(200, { app: 'ccp' }) });
  await r.door.live(LIVE);
  assert.equal(r.bridge.state, 'on');
  await r.door.live(null);
  assert.equal(r.bridge.state, 'none', 'panic, Lockdown or sign-out on the PC ends the pairing here too');
  assert.equal(lineOf(r.doc), BRIDGE_COPY.none);
  assert.equal(r.door.state().forgot, 1);

  const p = rig({ perm: 'granted', answer: () => res(200, { app: 'ccp' }) });
  p.state.pick = PLAY;
  await p.door.offer(PLAY.bridge);
  await p.door.live(null);
  assert.equal(p.bridge.state, 'on', 'an older CCP app sends its bridge only with a pick');
  assert.equal(lineOf(p.doc), BRIDGE_COPY.ready);

  const d = rig({ perm: 'granted', answer: () => res(200, { app: 'ccp' }) });
  await d.door.live(LIVE);
  await d.door.live(null, { dead: 'no-routes' });
  assert.equal(d.bridge.state, 'on', 'routes gone on this host: nothing is let go');
});

test('a PC-queued pick still reads as today: the live bridge serves it, the press goes by the pick', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  const r = rig({ perm: 'granted', storage, answer: () => res(200, { app: 'ccp' }) });
  await r.door.live(LIVE);
  r.state.pick = readIntent({ id: 'p2', mode: 'play', track: '107110', title: 'Pink haze', difficulty: 'medium', gentle: false });   // no bridge of its own
  r.door.render();
  assert.equal(lineOf(r.doc), BRIDGE_COPY.ready);
  assert.equal(r.doc.pressEnter(), true);
});

// ---- inside VR: a Session or Play picked there uses the bridge ----
test('a pick inside VR asks a pairing that did not answer yet once more, where the browser allows it unpressed', async () => {
  let n = 0, ok = false, perm = 'granted';
  const b = createBridge({ fetchFn: async () => { n++; if (!ok) throw new TypeError('Failed to fetch'); return res(200, { app: 'ccp' }); },
    permissions: { query: async () => ({ state: perm }) } });
  b.set(LIVE, 'live');
  assert.equal(await b.connect(), 'unreached');
  ok = true;
  const routes = cutRoutes('site', b);
  assert.equal(routes.resolve('107110'), null, 'not on yet');
  assert.equal(await routes.ready(), 'on');
  assert.equal(n, 2);
  assert.ok(routes.resolve('107110').startsWith('https://192.168.1.50:47820/__cut/resolve?id=107110&t='));
  assert.equal(await b.ensure(), 'on');
  assert.equal(n, 2, 'on stays on with no fetch');

  const q = createBridge({ fetchFn: async () => { n++; return res(200, { app: 'ccp' }); }, permissions: { query: async () => ({ state: 'prompt' }) } });
  q.set(LIVE, 'live');
  const before = n;
  assert.equal(await cutRoutes('site', q).ready(), 'paired', 'the question needs a press on the flat page: none here');
  assert.equal(n, before);

  const kit = createBridge({ fetchFn: async () => { n++; return res(200, { app: 'ccp' }); }, permissions: { query: async () => ({ state: 'granted' }) } });
  kit.set(LIVE, 'live');
  const k0 = n;
  await cutRoutes('kit', kit).ready();
  assert.equal(n, k0, 'the kit resolves videos itself: no bridge check');
});
