// Lane PAGE (the CCP home bridge): the flat page's step before Enter VR (bridgeDoor.js), the pairing riding in a pick
// (remote.js readIntent, listen.js), and a pick that brings its pairing connecting by itself only where the browser
// already allows it. Fake fetches and a tiny fake DOM only.
import test from 'node:test';
import assert from 'node:assert/strict';
import { returnUrlOf, installBridgeDoor } from '../bridgeDoor.js';
import { readIntent } from '../remote.js';
import { installListen } from '../listen.js';
import { createHouse } from '../contract.js';
import { createBridge } from '../../core/bridge.js';
import { memStore, fakeXr } from './fakes.mjs';

const TOKEN = 'T'.repeat(43);
const PC = 'https://192.168.1.50:47820/';
const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
const tick = () => new Promise((r) => setTimeout(r, 0));

test('the PC page sends the player back to this page without the pairing in it', () => {
  const loc = { origin: 'https://app.cclabs.app', pathname: '/dome-vr/dome/house/index.html', search: `?host=web&bridge=${encodeURIComponent(PC)}&bt=${TOKEN}&mode=play`, hash: '' };
  assert.equal(returnUrlOf(loc), 'https://app.cclabs.app/dome-vr/dome/house/index.html?host=web&mode=play');
  assert.equal(returnUrlOf({ ...loc, search: '?host=web&bridgeok=1' }), 'https://app.cclabs.app/dome-vr/dome/house/index.html?host=web', 'the marker never goes round again');
});

test('a pick carries the pairing; a stop never does; a bad one is left for the bridge to refuse', () => {
  const it = readIntent({ id: 'abc12345', mode: 'play', track: '107110', difficulty: 'hard', gentle: false, bridge: { url: PC, token: TOKEN } });
  assert.deepEqual(it.bridge, { url: PC, token: TOKEN });
  assert.deepEqual(readIntent({ id: 'abc12345', mode: 'drift', gentle: false, bridge: { url: PC, token: TOKEN } }).bridge, { url: PC, token: TOKEN });
  assert.equal(readIntent({ id: 'abc12345', mode: 'stop', reason: 'panic', gentle: false, bridge: { url: PC, token: TOKEN } }).bridge, undefined);
  assert.equal(readIntent({ id: 'abc12345', mode: 'play', track: '1', gentle: false, bridge: { url: 5, token: TOKEN } }).bridge, undefined);
  assert.equal(readIntent({ id: 'abc12345', mode: 'play', track: '1', gentle: false, bridge: 'x' }).bridge, undefined);
});

test('listen hands the pairing on before the pick moves the player', async () => {
  const house = createHouse({ storage: memStore() });
  const xr = fakeXr();
  const log = [];
  const actions = { toDoors: () => {}, enterDrift: async () => {}, openPicker: async () => { log.push('picker'); return true; },
    playId: (id) => { log.push('play:' + id); return true; }, stop: () => {}, bridge: (b) => log.push('bridge:' + b.url) };
  const l = installListen({ house, xr, storage: memStore(), actions });
  l.onIntent(readIntent({ id: 'abc12345', mode: 'play', track: '107110', gentle: false, bridge: { url: PC, token: TOKEN } }));
  await tick(); await tick();
  assert.deepEqual(log, ['bridge:' + PC, 'picker', 'play:107110']);
  assert.equal(l.stats().bridged, 1);
});

test('offer: inside the headset a pick connects at once where the browser allows it, and waits for the press where it does not', async () => {
  const xr = fakeXr();
  const hello = [];
  const fetchFn = async (url) => { hello.push(url); return res(200, { app: 'ccp', version: '7.5.0' }); };
  const granted = createBridge({ fetchFn, permissions: { query: async () => ({ state: 'granted' }) } });
  const d1 = installBridgeDoor({ bridge: granted, xr, doc: null });
  assert.equal(await d1.offer({ url: PC, token: TOKEN }), 'on');
  assert.equal(hello.length, 1);
  assert.equal(await d1.offer({ url: PC, token: TOKEN }), 'on', 'the same pairing again: no second check');
  assert.equal(hello.length, 1);
  const prompt = createBridge({ fetchFn, permissions: { query: async () => ({ state: 'prompt' }) } });
  const d2 = installBridgeDoor({ bridge: prompt, xr, doc: null });
  assert.equal(await d2.offer({ url: PC, token: TOKEN }), 'paired', 'the first request must follow a press');
  assert.equal(hello.length, 1);
  assert.equal(await d2.offer({ url: 'https://8.8.8.8/', token: TOKEN }), 'paired', 'a public address is never taken');
});

