// Lane LINK (2026-12-11, brief C:/wt-vr-kit/ccp/BRIEF-1211.md, Mort's report and Wobberjockey's): a pick sent from the
// PC lands in its mode after the house's ONE Enter VR press; the house waits on the website's first answer before it
// lets anyone in; with no CCP app the words say what to do.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRemote, readIntent, openedFromSearch, searchWithoutIntent, staleIntent, enterLabel, REMOTE } from '../remote.js';
import { installListen } from '../listen.js';
import { lobbyView, installBridgeDoor, BRIDGE_COPY, LOBBY } from '../bridgeDoor.js';
import { createBridge } from '../../core/bridge.js';
import { createHouse } from '../contract.js';
import { COPY as STREAM_COPY, splitLine } from '../../cut/stream/panels.js';
import { memStore, fakeXr } from './fakes.mjs';

const res = (status, body) => ({ status, ok: status >= 200 && status < 300, json: async () => body, headers: { get: () => null } });
function timers() {
  const q = [];
  return {
    setTimer: (fn, ms) => { const h = { fn, ms }; q.push(h); return h; },
    clearTimer: (h) => { const i = q.indexOf(h); if (i >= 0) q.splice(i, 1); },
    async poll() { const i = q.findIndex((h) => h.ms !== REMOTE.beatMs); const h = q.splice(i, 1)[0]; await h.fn(); await new Promise((r) => setTimeout(r, 0)); },
  };
}
const NOW = Date.parse('2026-12-11T12:00:00Z');
const at = (minsAgo) => new Date(NOW - minsAgo * 60000).toISOString();
function remoteRig(answers, { storage = memStore(), opened = null } = {}) {
  const urls = [], got = [], t = timers();
  const fetchFn = async (url) => {
    if (url.startsWith('/api/vr/headset')) return res(200, { ok: true });
    urls.push(url);
    return answers.shift() || res(200, { intent: null, bridge: null });
  };
  const r = createRemote({ fetchFn, storage, opened, now: () => NOW, setTimer: t.setTimer, clearTimer: t.clearTimer, onIntent: (it, o) => got.push([it.id, o.first]) });
  return { r, t, urls, got, storage };
}
const SESSION = { id: 'mmxj06y00', mode: 'session', track: '39326', title: 'A video', show: 'plain', gentle: false, at: at(1) };

test('the address names the pick the lobby opened this page for; the address is cleaned of it, nothing else', () => {
  assert.equal(openedFromSearch('?host=web&intent=mmxj06y00&mode=session&track=39326&show=plain&gentle=0'), 'mmxj06y00');
  assert.equal(openedFromSearch('?host=web'), null);
  assert.equal(openedFromSearch('?intent=' + encodeURIComponent('<b>')), null, 'only an id shape');
  assert.equal(searchWithoutIntent('?host=web&intent=mmxj06y00&mode=session&track=39326&show=plain&difficulty=easy&niche=goon&gentle=0'), '?host=web');
  assert.equal(searchWithoutIntent('?intent=a&mode=play'), '');
});

test('an older lobby marked the pick as taken before it opened the page: the page still takes it, once', async () => {
  const storage = memStore();
  storage.setItem(REMOTE.lastKey, SESSION.id);   // what VrRemote.tsx on a3b105cf wrote on its press
  const x = remoteRig([res(200, { intent: SESSION, bridge: null }), res(200, { intent: null, bridge: null })], { storage, opened: SESSION.id });
  x.r.start();
  await x.t.poll(); await x.t.poll();
  assert.deepEqual(x.urls, ['/api/vr/intent', '/api/vr/intent?after=' + SESSION.id], 'the first poll asks for the newest, then after it');
  assert.deepEqual(x.got, [[SESSION.id, true]], 'heard once, as the first answer (the flat page arms its button)');
  assert.equal(storage.getItem(REMOTE.lastKey), SESSION.id, 'a reload never takes it again');
  assert.equal(x.r.stats().reopened, true);
  // the same page again, its address already cleaned: nothing to take
  const y = remoteRig([], { storage, opened: null });
  y.r.start(); await y.t.poll();
  assert.deepEqual(y.urls, ['/api/vr/intent?after=' + SESSION.id]);
  assert.deepEqual(y.got, []);
});

test('the newest intent wins over the one the address names; one older than ten minutes is never acted on', async () => {
  const storage = memStore();
  storage.setItem(REMOTE.lastKey, SESSION.id);
  const newer = { ...SESSION, id: 'mmxj0play1', mode: 'play', difficulty: 'hard', show: undefined, at: at(0) };
  const x = remoteRig([res(200, { intent: newer, bridge: null })], { storage, opened: SESSION.id });
  x.r.start(); await x.t.poll();
  assert.deepEqual(x.got, [['mmxj0play1', true]]);
  const old = remoteRig([res(200, { intent: { ...SESSION, id: 'mmxjold001', at: at(11) }, bridge: null })]);
  old.r.start(); await old.t.poll();
  assert.deepEqual(old.got, [], 'eleven minutes old: read, never acted on');
  assert.equal(old.r.stats().stale, 1);
  assert.equal(old.storage.getItem(REMOTE.lastKey), 'mmxjold001');
  assert.equal(staleIntent({ at: at(9) }, NOW), false);
  assert.equal(staleIntent({ at: 'not a date' }, NOW), false, 'an unreadable time is left to the server');
});

test('no second Enter VR: the armed button names the pick, and its one press lands in the mode without the picker waiting on the player', async () => {
  const house = createHouse({ storage: memStore() });
  const xr = fakeXr(); xr.presenting = false;
  const log = [];
  const btn = { text: null, set(t) { this.text = t; } };
  const actions = {
    toDoors: () => log.push('doors'), enterDrift: async () => log.push('drift'),
    openPicker: async (kind, choice) => { log.push('picker:' + kind + ':' + JSON.stringify(choice)); house.go('doors', { picker: kind, ...choice }); return true; },
    playId: (id) => { log.push('play:' + id); return true; }, stop: () => log.push('stop'),
  };
  for (const raw of [SESSION, { ...SESSION, id: 'mmxj0play2', mode: 'play', difficulty: 'medium', show: undefined }]) {
    log.length = 0;
    const l = installListen({ house, xr, storage: memStore(), actions, button: btn, now: () => NOW });
    const it = readIntent(raw);
    l.onIntent(it, { first: true });
    assert.equal(btn.text, enterLabel(it), 'the one button names the pick');
    assert.deepEqual(log, [], 'nothing moves before the press');
    xr.emit('start');
    await new Promise((r) => setTimeout(r, 0));
    assert.deepEqual(log, ['picker:' + raw.mode + ':' + JSON.stringify(raw.mode === 'play' ? { difficulty: 'medium' } : { session: 'plain' }), 'play:39326'], 'the press lands the video');
    l.dispose();
  }
  // a pick that waited on the button past ten minutes is dropped at the press
  log.length = 0;
  const l = installListen({ house, xr, storage: memStore(), actions, button: btn, now: () => NOW + 11 * 60000 });
  l.onIntent(readIntent({ ...SESSION, at: new Date(NOW).toISOString() }), { first: true });
  xr.emit('start');
  await new Promise((r) => setTimeout(r, 0));
  assert.deepEqual(log, []);
  assert.equal(btn.text, null);
});

function doorRig({ base = 'site', clock = { t: NOW } } = {}) {
  const storage = memStore();
  const xr = fakeXr(); xr.presenting = false;
  const bridge = createBridge({ fetchFn: async () => { throw new TypeError('Failed to fetch'); }, storage, permissions: { query: async () => ({ state: 'granted' }) } });
  const door = installBridgeDoor({ bridge, base, xr, doc: null, storage, now: () => clock.t, win: null, browser: { id: 'quest', engine: 'chromium', pc: false } });
  return { door, clock, xr };
}

test('the PC link still unknown: Enter VR and the doors wait for the website\'s first answer, a few seconds at most', async () => {
  assert.deepEqual(lobbyView({ base: 'site', waiting: true }), { line: BRIDGE_COPY.trying, card: null, gate: 'wait' });
  assert.equal(lobbyView({ base: 'kit', waiting: true }).gate, 'enter', 'the kit never waits');
  assert.equal(lobbyView({ base: 'site', waiting: true, presenting: true }).gate, 'enter', 'nothing is held inside the headset');
  const a = doorRig();
  assert.equal(a.door.waiting(), true, 'from the load');
  assert.equal(a.door.press(), true, 'the press is taken, VR is not entered');
  assert.equal(a.door.state().entered, 0);
  a.door.listening();
  a.clock.t += LOBBY.linkWaitMs - 1;
  assert.equal(a.door.waiting(), true);
  a.clock.t += 2;
  assert.equal(a.door.waiting(), false, 'no answer in linkWaitMs: the press goes on (Drift works without the PC)');
  // the answer comes: no CCP app for the account, the plain words
  const b = doorRig();
  b.door.listening();
  await b.door.live(null, {});
  assert.equal(b.door.waiting(), false);
  assert.deepEqual(b.door.view(), { line: BRIDGE_COPY.none, card: null, gate: 'enter' });
  // signed in, the answer carried no bridge field (an older website): the status ends the wait
  const c = doorRig();
  c.door.heard();
  assert.equal(c.door.waiting(), false);
  // the cap from the load, when the poll never starts
  const d = doorRig();
  d.clock.t += LOBBY.linkCapMs + 1;
  assert.equal(d.door.waiting(), false);
  assert.equal(doorRig({ base: 'kit' }).door.waiting(), false);
});

test('no CCP app bridge: the flat page and the panel in VR say what to do, in plain words', () => {
  for (const t of [BRIDGE_COPY.none, BRIDGE_COPY.nopair, STREAM_COPY.needApp]) {
    assert.match(t, /CCP app/);
    assert.match(t, /VR page/);
    assert.match(t, /same Wi-Fi/);
    assert.doesNotMatch(t, /[\u2013\u2014!]/);
  }
  const two = splitLine(STREAM_COPY.needApp);
  assert.ok(two && two.length === 2 && two.every((l) => l.length <= 75), 'the panel draws it on two lines');
  assert.equal(splitLine('short'), null);
  assert.equal(lobbyView({ base: 'site', live: 'none' }).line, BRIDGE_COPY.none);
  assert.equal(lobbyView({ base: 'site', pick: { mode: 'play' }, bridge: 'none', live: 'none' }).line, BRIDGE_COPY.nopair);
});

test('the house page wires it: the press is held from boot, the doors refuse while waiting, the remote knows the opened pick', () => {
  const src = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  const boot = src.indexOf('await boot({ canvas })'), hold = src.indexOf('const earlyHold'), door = src.indexOf('installBridgeDoor({');
  assert.ok(boot > 0 && hold > boot && door > hold, 'the early hold sits between the boot and the lobby');
  assert.match(src, /if \(earlyHold\) earlyHold\.off\(\);/);
  assert.match(src, /\(!xr\.presenting && \(bridgeDoor\.waiting\(\) \|\| bridgeDoor\.door\(\)\)\)/);   // preview bug 25 widened it
  assert.match(src, /createRemote\(\{ storage: store, opened: openedId,/);
  assert.match(src, /if \(st !== 'unknown'\) bridgeDoor\.heard\(\);/);
  assert.match(src, /remote\.start\(\);\s*\n\s*bridgeDoor\.listening\(\);/);
});
