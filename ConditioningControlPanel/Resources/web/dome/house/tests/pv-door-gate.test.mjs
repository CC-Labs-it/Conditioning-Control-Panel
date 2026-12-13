// Preview bug 25 (Sod, 11 December): on the flat page the Hypnodrome's doors answered before Enter VR, so a visitor who
// pressed a door skipped the one-time steps that link the headset to the CCP app (the Allow card, the certificate
// card). A door pressed on the flat page now goes through the same lobby gate as the Enter VR button: while the lobby
// wants a step, the door press opens that step and the door does nothing; once the press would enter VR, the door
// answers as before. Inside VR nothing changes. Fake fetches and a tiny fake DOM only.
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { installBridgeDoor, BRIDGE_COPY } from '../bridgeDoor.js';
import { readIntent } from '../remote.js';
import { createBridge } from '../../core/bridge.js';
import { memStore, fakeXr } from './fakes.mjs';

const TOKEN = 'L'.repeat(43);
const PC = 'https://192.168.1.50:47820/';
const LIVE = { url: PC, token: TOKEN };
const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body, headers: { get: () => null } });
const tick = async (n = 4) => { for (let i = 0; i < n; i++) await new Promise((r) => setTimeout(r, 0)); };
const QUEST = { id: 'quest', engine: 'chromium', pc: false };
const PLAY = readIntent({ id: 'abc12345', mode: 'play', track: '107110', title: 'Pink haze', difficulty: 'medium', gentle: false, bridge: LIVE });

function fakeDoc() {
  const byId = new Map();
  const el = (tag) => ({ tag, id: '', hidden: false, style: {}, textContent: '', children: [], ls: {}, attrs: {},
    setAttribute(k, v) { this.attrs[k] = v; }, addEventListener(k, fn) { (this.ls[k] = this.ls[k] || []).push(fn); },
    appendChild(c) { this.children.push(c); c.parentNode = this; if (c.id) byId.set(c.id, c); },
    replaceChildren(...cs) { this.children = []; for (const c of cs) this.appendChild(c); },
    removeChild(c) { this.children = this.children.filter((x) => x !== c); },
    click() { for (const fn of this.ls.click || []) fn({ stopPropagation() {} }); } });
  const body = el('body');
  const enter = el('button'); enter.id = 'enter-vr'; body.appendChild(enter);
  const find = (id) => byId.get(id) || null;
  return { body, createElement: el, getElementById: find, addEventListener() {}, removeEventListener() {} };
}

function rig({ perm = 'prompt', answer = () => { throw new TypeError('Failed to fetch'); } } = {}) {
  const doc = fakeDoc();
  const xr = fakeXr(); xr.presenting = false;
  const state = { perm, answer, urls: [], pick: null };
  const storage = memStore();
  const bridge = createBridge({ fetchFn: async (u) => { state.urls.push(u); return state.answer(); }, storage,
    permissions: { query: async () => ({ state: state.perm }) } });
  const loc = { origin: 'https://app.cclabs.app', pathname: '/dome-vr/dome/house/index.html', search: '', hash: '' };
  const door = installBridgeDoor({ bridge, base: 'site', xr, doc, loc, nav: () => {}, storage, pick: () => state.pick, win: null, browser: QUEST });
  door.heard();
  return { doc, xr, bridge, door, state };
}
const cardShown = (doc) => !doc.getElementById('bridge-card').hidden;

test('the CCP app runs and the headset never asked: a door on the flat page opens the Allow card and does not open', async () => {
  const r = rig();
  await r.door.live(LIVE);
  await tick();
  assert.equal(typeof r.door.door, 'function', 'the lobby has a gate for the doors');
  assert.equal(r.door.door(), true, 'the lobby took the door press');
  assert.equal(cardShown(r.doc), true, 'the one-time Allow card is up');
  assert.equal(r.door.state().step, 'ask');
  assert.equal(r.door.door(), true, 'a second door press while the card is up does nothing either');
});

test('a pick waits on the CCP app: a door press leads to the same step as Enter VR', async () => {
  const r = rig();
  r.state.pick = PLAY;
  await r.door.offer(PLAY.bridge);
  assert.equal(r.door.door(), true);
  assert.equal(r.door.state().step, 'ask');
});

test('the press would enter VR: the door answers as before (Drift with no CCP app, the bridge on, the kit, inside VR)', async () => {
  const none = rig();
  await none.door.live(null);
  assert.equal(none.door.door(), false, 'no CCP app for the account: Drift needs nothing from the PC');
  assert.equal(cardShown(none.doc), false);

  const on = rig({ perm: 'granted', answer: () => res(200, { app: 'ccp', version: '7.5.0' }) });
  await on.door.live(LIVE);
  await tick();
  assert.equal(on.bridge.state, 'on');
  assert.equal(on.door.door(), false, 'linked already: the door opens');

  const inside = rig();
  await inside.door.live(LIVE);
  inside.xr.presenting = true;
  assert.equal(inside.door.door(), false, 'inside VR the lobby never holds a door');
  assert.equal(inside.door.state().step, null);
  assert.equal(BRIDGE_COPY.found.length > 0, true);
});

test('house/main.js sends every flat-page door press through the lobby gate', () => {
  const src = readFileSync(new URL('../main.js', import.meta.url), 'utf8');
  const line = src.split('\n').find((l) => l.includes('const refuse = '));
  assert.ok(line, 'the refuse wrapper exists');
  assert.match(line, /bridgeDoor\.door\(\)/, 'the doors ask the lobby before they answer on the flat page');
});
