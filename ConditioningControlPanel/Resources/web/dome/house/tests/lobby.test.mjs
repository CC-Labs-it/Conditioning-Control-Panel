// Lane HSUX (the owner's "fix the Ux, make it dumb proof", 2026-12-10): the flat page's one button once the CCP app sent a
// video (house/bridgeDoor.js lobbyView and installBridgeDoor), the browser-aware one-time cards (house/browser.js), the
// return from the bridge's accept page (core/bridge.js okFromSearch), and Apple Vision Pro's look and pinch
// (help/device.js). Fake fetches, a tiny fake DOM and real user agent strings only.
import test from 'node:test';
import assert from 'node:assert/strict';
import { lobbyView, installBridgeDoor, cardFor, needsBridge, BRIDGE_COPY, LOBBY } from '../bridgeDoor.js';
import { browserOf, certStepsOf, CERT_STEPS, PC_NOTE } from '../browser.js';
import { createBridge, okFromSearch, searchWithoutPair } from '../../core/bridge.js';
import { readIntent } from '../remote.js';
import { memStore, fakeXr } from './fakes.mjs';

const TOKEN = 'T'.repeat(43);
const PC = 'https://192.168.1.50:47820/';
const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
const tick = async (n = 4) => { for (let i = 0; i < n; i++) await new Promise((r) => setTimeout(r, 0)); };
const PLAY = readIntent({ id: 'abc12345', mode: 'play', track: '107110', title: 'Pink haze', difficulty: 'medium', gentle: false, bridge: { url: PC, token: TOKEN } });
const QUEST = { id: 'quest', engine: 'chromium', pc: false };

// ---- the pure view ----
test('no pick: the website says what to do on the PC and Enter VR goes to Drift; the kit shows nothing new', () => {
  // lane LOBBY2: the line waits for the first intent answer, then says to open the CCP app (no live bridge)
  assert.deepEqual(lobbyView({ base: 'site' }), { line: null, card: null, gate: 'enter' });
  assert.deepEqual(lobbyView({ base: 'site', live: 'none' }), { line: BRIDGE_COPY.none, card: null, gate: 'enter' });
  assert.deepEqual(lobbyView({ base: 'kit' }), { line: null, card: null, gate: 'enter' });
  // lane LINK: what to do in plain words: the CCP app, its VR page, the same Wi-Fi
  assert.match(BRIDGE_COPY.none, /open the CCP app on your PC, go to its VR page, and keep the PC and this headset on the same Wi-Fi\. Drift works without the CCP app/);
  assert.equal(lobbyView({ base: 'site', pick: { mode: 'drift' } }).gate, 'enter', 'Drift needs nothing from the PC');
  assert.equal(lobbyView({ base: 'kit', pick: PLAY, bridge: 'unreached' }).gate, 'enter', 'the kit resolves videos itself');
  assert.equal(lobbyView({ base: 'site', pick: PLAY, presenting: true }).line, null, 'nothing drawn inside the headset');
  assert.equal(needsBridge(PLAY, 'site'), true);
  assert.equal(needsBridge({ mode: 'session' }, 'site'), true);
});

test('a returning headset: the bridge already answers, so the one press enters VR', () => {
  assert.deepEqual(lobbyView({ pick: PLAY, bridge: 'on', perm: 'granted', asked: true, trusted: true }), { line: BRIDGE_COPY.ready, card: null, gate: 'enter' });
});

test('the first time: the press opens the local network card where the browser has that question, a fetch where it has not', () => {
  assert.equal(lobbyView({ pick: PLAY, bridge: 'paired', perm: 'prompt' }).gate, 'ask');
  assert.equal(lobbyView({ pick: PLAY, bridge: 'paired', perm: 'prompt' }).line, BRIDGE_COPY.sent, 'no failure wording before the first step');
  assert.equal(lobbyView({ pick: PLAY, bridge: 'paired', perm: 'unknown' }).gate, 'connect', 'no Local Network Access here: no card for it');
  assert.equal(lobbyView({ pick: PLAY, bridge: 'unreached', perm: 'granted' }).gate, 'connect');
  assert.equal(lobbyView({ pick: PLAY, bridge: 'unreached', perm: 'granted' }).line, BRIDGE_COPY.sent, 'a failed quiet check before the certificate is a normal step');
  const ask = lobbyView({ pick: PLAY, bridge: 'paired', perm: 'prompt', step: 'ask', browser: QUEST });
  assert.equal(ask.gate, 'card');
  assert.equal(ask.card.id, 'ask');
  assert.match(ask.card.body, /Press Allow/);
  const cert = lobbyView({ pick: PLAY, bridge: 'unreached', perm: 'granted', step: 'cert', browser: QUEST });
  assert.match(cert.card.body, /Press Advanced, then Proceed/);
});

test('real failures get their own line with the one thing to do; a press while a check runs does nothing', () => {
  assert.deepEqual(lobbyView({ pick: PLAY, bridge: 'unreached', perm: 'granted', asked: true, trusted: true }), { line: BRIDGE_COPY.lost, card: null, gate: 'connect' });
  assert.equal(lobbyView({ pick: PLAY, bridge: 'unreached', perm: 'denied', asked: true }).line, BRIDGE_COPY.denied);
  assert.deepEqual(lobbyView({ pick: PLAY, bridge: 'trying' }), { line: BRIDGE_COPY.trying, card: null, gate: 'wait' });
  assert.equal(lobbyView({ pick: PLAY, bridge: 'refused' }).gate, 'hold');
  assert.equal(lobbyView({ pick: PLAY, bridge: 'wrong' }).gate, 'hold');
  assert.equal(lobbyView({ pick: PLAY, bridge: 'none' }).line, BRIDGE_COPY.nopair);
});

test('the words: no em-dash, en-dash or exclamation mark, the thing named, never "could not reach"', () => {
  const all = [];
  for (const [k, v] of Object.entries(BRIDGE_COPY)) {
    if (typeof v === 'string') all.push(v);
    else for (const b of [null, QUEST, { engine: 'safari' }, { engine: 'chromium', pc: true }]) { const c = cardFor(k, b); all.push(c.title, c.body, c.button); }
  }
  for (const line of [...all, ...Object.values(CERT_STEPS), PC_NOTE]) {
    assert.ok(!/[–—!]/.test(line), 'no em-dash, en-dash or exclamation mark: ' + line);
    assert.ok(!/could not reach/i.test(line), line);
  }
  for (const v of Object.values(BRIDGE_COPY)) if (typeof v === 'string') assert.ok(/CCP app/.test(v), 'names the CCP app: ' + v);
});

// ---- browsers, by real user agent strings ----
const UA = {
  quest: 'Mozilla/5.0 (X11; Linux x86_64; Quest 3) AppleWebKit/537.36 (KHTML, like Gecko) OculusBrowser/37.0.0.4.80 SamsungBrowser/4.0 Chrome/132.0.6834.163 VR Safari/537.36',
  pico: 'Mozilla/5.0 (Linux; Android 12; A9210 Build/SKQ1.230329.001; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/116.0.5845.163 PicoBrowser/4.0.0 Mobile VR Safari/537.36',
  wolvic: 'Mozilla/5.0 (Android 12; Mobile VR; rv:121.0) Gecko/121.0 Firefox/121.0 Wolvic/1.7.0',
  androidxr: 'Mozilla/5.0 (Linux; Android 14; SM-I610 Build/UP1A.231005.007) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/141.0.7390.111 Mobile Safari/537.36',
  chromeAndroid: 'Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36',
  visionos: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/2.0 Safari/605.1.15',
  pcChrome: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36',
  pcEdge: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.2903.86',
  pcFirefox: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:133.0) Gecko/20100101 Firefox/133.0',
};
test('each headset browser is known by its user agent and gets its own certificate buttons', () => {
  const b = (k, o) => browserOf(UA[k], o);
  assert.deepEqual([b('quest').id, b('quest').engine, b('quest').pc], ['quest', 'chromium', false]);
  assert.deepEqual([b('pico').id, b('pico').engine], ['pico', 'chromium']);
  assert.deepEqual([b('wolvic').id, b('wolvic').engine], ['wolvic', 'gecko']);
  assert.deepEqual([b('androidxr').id, b('androidxr').engine], ['androidxr', 'chromium']);
  assert.equal(b('chromeAndroid').id, 'chrome-android');
  assert.deepEqual([b('visionos', { touchPoints: 5, xr: true }).id, b('visionos', { touchPoints: 5 }).engine], ['visionos', 'safari']);
  assert.equal(b('visionos').id, 'other', 'a Mac with no touch and no WebXR is no headset');
  assert.deepEqual([b('pcChrome').id, b('pcChrome').pc], ['pc-chrome', true]);
  assert.deepEqual([b('pcEdge').id, b('pcEdge').engine], ['pc-edge', 'edge']);
  assert.deepEqual([b('pcFirefox').id, b('pcFirefox').engine], ['pc-firefox', 'gecko']);
  assert.equal(browserOf('').engine, 'unknown');
  assert.equal(certStepsOf(b('quest')), 'Press Advanced, then Proceed');
  assert.equal(certStepsOf(b('wolvic')), 'Press Advanced, then Accept the Risk and Continue');
  assert.equal(certStepsOf(b('visionos', { xr: true })), 'Press Show Details, then visit this website, then Visit Website');
  assert.equal(certStepsOf(b('pcEdge')), 'Press Advanced, then Continue');
  assert.match(certStepsOf(browserOf('curl/8')), /the button that lets you continue/);
  assert.match(cardFor('cert', b('pcChrome')).body, /the browser shows a warning/);
  assert.ok(cardFor('cert', b('pcChrome')).body.endsWith(PC_NOTE), 'PC VR: the step shows on the PC screen');
  assert.ok(!cardFor('cert', b('quest')).body.includes(PC_NOTE));
});

// ---- the bridge's return marker ----
test('the accept page\'s marker is read once and never kept in the address', () => {
  assert.equal(okFromSearch('?host=web&bridgeok=1'), true);
  assert.equal(okFromSearch('?host=web'), false);
  assert.equal(okFromSearch('?bridgeok=0'), false);
  assert.equal(searchWithoutPair('?host=web&bridgeok=1'), '?host=web');
});

test('the permission as the browser reads it: granted, prompt, denied, or unknown when it has no such question', async () => {
  const perm = (state) => ({ query: async () => ({ state }) });
  assert.equal(await createBridge({ permissions: perm('prompt') }).permission(), 'prompt');
  assert.equal(await createBridge({ permissions: perm('granted') }).permission(), 'granted');
  assert.equal(await createBridge({ permissions: { query: async () => { throw new TypeError('unknown name'); } } }).permission(), 'unknown');
  assert.equal(await createBridge({ permissions: null }).permission(), 'unknown');
});

// ---- the flat page, driven as a player would ----
/** The least DOM the lobby needs, with the Enter button and a document capture listener that runs before session.js. */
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
  let entered = 0;
  return { body, createElement: el, getElementById: find,
    addEventListener(k, fn, cap) { if (k === 'click' && cap) capture.push(fn); },
    removeEventListener(k, fn) { const i = capture.indexOf(fn); if (i >= 0) capture.splice(i, 1); },
    /** The player presses Enter: the capture listeners first, session.js's own (requestSession) only if none stopped it. */
    pressEnter() { let stopped = false; const ev = { target: enter, stopImmediatePropagation() { stopped = true; }, preventDefault() {} };
      for (const fn of capture) fn(ev); if (!stopped) entered++; return !stopped; },
    get entered() { return entered; } };
}
const lineOf = (doc) => doc.getElementById('bridge-door').children[0].textContent;
const cardShown = (doc) => !doc.getElementById('bridge-card').hidden;

function rig({ perm = 'prompt', answer = () => { throw new TypeError('Failed to fetch'); }, storage = memStore(), browser = QUEST } = {}) {
  const doc = fakeDoc();
  const xr = fakeXr(); xr.presenting = false;
  const state = { perm, answer, urls: [], went: [], pick: null };
  const bridge = createBridge({ fetchFn: async (u) => { state.urls.push(u); return state.answer(); }, storage,
    permissions: { query: async () => ({ state: state.perm }) } });
  const loc = { origin: 'https://app.cclabs.app', pathname: '/dome-vr/dome/house/index.html', search: '?host=web', hash: '' };
  const door = installBridgeDoor({ bridge, base: 'site', xr, doc, loc, nav: (u) => state.went.push(u), storage, pick: () => state.pick, win: null, browser });
  door.heard();   // lane LINK: the website answered (a pick only comes from an answer)
  return { doc, xr, bridge, door, state, storage };
}

test('first time on a Quest: Enter opens the Allow card, its button fetches, a failure leads to the certificate card, the trip back connects and Enter enters', async () => {
  const r = rig();
  await tick();
  await r.door.live(null);   // lane LOBBY2: the intent poll answered with no live bridge (an older CCP app)
  assert.equal(lineOf(r.doc), BRIDGE_COPY.none, 'nothing sent yet');
  assert.equal(r.doc.pressEnter(), true, 'no pick: Enter VR goes to Drift as ever');
  // the PC sends Play: the pairing arrives, the permission is still a question, so nothing is fetched before a press
  r.state.pick = PLAY;
  await r.door.offer(PLAY.bridge);
  assert.equal(r.state.urls.length, 0);
  assert.equal(lineOf(r.doc), BRIDGE_COPY.sent);
  // press 1: the card that says what the headset is about to ask, and the Enter button steps aside
  assert.equal(r.doc.pressEnter(), false, 'the lobby took the press: no VR yet');
  assert.equal(cardShown(r.doc), true);
  assert.match(r.doc.getElementById('bridge-card').children[1].textContent, /Press Allow/);
  assert.equal(r.doc.getElementById('enter-vr').style.visibility, 'hidden', 'one button at a time');
  assert.equal(r.doc.pressEnter(), false, 'a press on the hidden Enter while the card is up does nothing');
  // press 2: the card's button; the fetch starts inside that press (the browser's prompt needs it)
  r.doc.getElementById('bridge-card-go').click();
  assert.equal(r.state.urls.length, 1, 'the fetch starts inside the press');
  assert.equal(lineOf(r.doc), BRIDGE_COPY.trying);
  assert.equal(r.doc.pressEnter(), false, 'a repeat press while looking does nothing harmful');
  assert.equal(r.state.urls.length, 1);
  r.state.perm = 'granted';   // the player pressed Allow
  await tick();
  assert.equal(r.bridge.state, 'unreached');
  assert.equal(r.door.state().step, 'cert', 'the certificate is the next normal step, never a failure line');
  assert.match(r.doc.getElementById('bridge-card').children[1].textContent, /Press Advanced, then Proceed/);
  // press 3: the card's button opens the accept page, with the way back, and keeps the pick for the trip
  r.doc.getElementById('bridge-card-go').click();
  assert.equal(r.state.went.length, 1);
  assert.ok(r.state.went[0].startsWith(PC + '__bridge/accept?return=' + encodeURIComponent('https://app.cclabs.app/dome-vr/dome/house/index.html?host=web')));
  assert.ok(JSON.parse(r.storage.getItem(LOBBY.pickKey)).it.track === '107110');

  // the page comes back by itself (?bridgeok=1): a fresh page, the same storage; it connects on its own
  const back = rig({ perm: 'granted', storage: r.storage, answer: () => res(200, { app: 'ccp', version: '7.5.0' }) });
  back.bridge.restore();
  const kept = back.door.takePick();
  assert.equal(kept.track, '107110', 'the pick waited through the trip');
  assert.equal(back.door.takePick(), null, 'once');
  back.door.returned();
  back.state.pick = kept;
  await back.door.offer(kept.bridge);
  assert.equal(back.bridge.state, 'on');
  assert.equal(lineOf(back.doc), BRIDGE_COPY.ready);
  assert.equal(back.doc.pressEnter(), true, 'press 4 enters VR');
  assert.equal(back.door.state().trusted, true);
});

test('returning: a pick connects quietly before the press, and the one press enters VR', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  const r = rig({ perm: 'granted', storage, answer: () => res(200, { app: 'ccp' }) });
  r.state.pick = PLAY;
  await r.door.offer(PLAY.bridge);
  assert.equal(r.state.urls.length, 1, 'the quiet check ran when the pick arrived');
  assert.equal(r.doc.pressEnter(), true);
  assert.equal(cardShown(r.doc), false);
});

test('a browser with no Local Network Access question never shows that card; the press fetches at once', async () => {
  const r = rig({ perm: 'unknown' });
  r.state.pick = PLAY;
  await r.door.offer(PLAY.bridge);
  r.state.urls.length = 0;
  r.bridge.forget(); r.bridge.set(PLAY.bridge);   // as if the quiet check had not run
  assert.equal(r.doc.pressEnter(), false);
  assert.equal(r.state.urls.length, 1, 'the press itself fetched');
  await tick();
  assert.equal(r.door.state().step, 'cert');
});

test('once trusted, a failure is a real one: its own line, the press tries again, no certificate card', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  const r = rig({ perm: 'granted', storage });
  r.state.pick = PLAY;
  await r.door.offer(PLAY.bridge);
  assert.equal(r.bridge.state, 'unreached');
  assert.equal(lineOf(r.doc), BRIDGE_COPY.lost);
  assert.equal(r.doc.pressEnter(), false);
  await tick();
  assert.equal(r.door.state().step, null);
  assert.equal(lineOf(r.doc), BRIDGE_COPY.lost);
  r.state.answer = () => res(200, { app: 'ccp' });
  r.doc.pressEnter();
  await tick();
  assert.equal(lineOf(r.doc), BRIDGE_COPY.ready, 'the app is back: the next press enters');
});

test('a kept pick older than the server keeps it is dropped', () => {
  const storage = memStore();
  storage.setItem(LOBBY.pickKey, JSON.stringify({ it: PLAY, at: Date.now() - LOBBY.pickMs - 1 }));
  const r = rig({ storage });
  assert.equal(r.door.takePick(), null);
});

// ---- Apple Vision Pro: look and pinch ----
test('Apple Vision Pro: a transient pointer reads as look and pinch, never a stick or a button', async () => {
  const { detectDevice, phraseOf, runsOf, plainOf, glyphOf, GAZE } = await import('../help/device.js');
  const pinch = { handedness: 'none', targetRayMode: 'transient-pointer', profiles: ['generic-hand-select'] };
  const d = detectDevice({ sources: [pinch], presenting: true, userAgent: UA.visionos });
  assert.equal(d.kind, 'gaze');
  assert.equal(detectDevice({ sources: [{ targetRayMode: 'transient-pointer', profiles: [] }], presenting: true }).kind, 'gaze');
  assert.equal(detectDevice({ sources: [], presenting: true, userAgent: UA.visionos }), GAZE, 'between pinches');
  assert.equal(detectDevice({ sources: [{ handedness: 'left', profiles: ['generic-hand'], hand: {} }], presenting: true, userAgent: UA.visionos }).kind, 'gaze', 'tracked hands on visionOS stay look and pinch');
  assert.equal(detectDevice({ sources: [{ handedness: 'left', profiles: ['generic-hand'], hand: {} }], presenting: true, userAgent: UA.quest }).kind, 'hands', 'a Quest with hands is unchanged');
  assert.equal(phraseOf('aim', d), '[look] at');
  assert.equal(phraseOf('trigger', d), '[pinch] thumb and finger');
  assert.equal(phraseOf('stickLR', d), null, 'no stick');
  assert.equal(plainOf(runsOf('{}', 'options', d)), 'look at the yellow options line and pinch');
  assert.ok(!/\b[ABXY]\b|stick|button|controller/.test(['look', 'aim', 'trigger', 'options'].map((c) => phraseOf(c, d)).join(' ')));
  assert.equal(glyphOf('trigger', d).name, 'pinch');
  assert.equal(glyphOf('aim', d).name, 'eye');
  assert.equal(d.button, false);
  assert.equal(d.stick, null);
});
