// Preview bug 2 (12 Dec 2026, ccp-bugs #1861, Mort on 7.4.7 and the preview): the CCP app sent a video, the headset said
// it was linked, and inside VR the pick read "need the CCP app". Two page faults: the site's cut routes could never ask
// a pairing that had not answered yet (the wrapper in core/webhost.js had no ensure), and the pick waiting on the Enter
// button lived only in memory, so a page load before the press lost it (the remote never hears that id again).
import test from 'node:test';
import assert from 'node:assert/strict';
import { resolveDomeHost } from '../../core/webhost.js';
import { createBridge } from '../../core/bridge.js';
import { installListen, ARMED } from '../listen.js';
import { readIntent, enterLabel } from '../remote.js';
import { createHouse } from '../contract.js';
import { memStore, fakeXr } from './fakes.mjs';

const TOKEN = 'tok_' + 'a'.repeat(40);
const PC = 'https://192.168.1.50:47820/';
const res = (status, body) => ({ ok: status >= 200 && status < 300, status, json: async () => body, headers: { get: () => null } });
const NOW = Date.parse('2026-12-12T12:00:00Z');
const at = (minsAgo) => new Date(NOW - minsAgo * 60000).toISOString();
const SESSION = { id: 'mmxj06y00', mode: 'session', track: '113466', title: 'Bambi Tiktok 1 - CCP Enhanced', show: 'plain', gentle: false, at: at(1) };

test('a Session picked inside VR on the website asks a pairing that did not answer yet once more, through the host the page uses', async () => {
  let answer = null;   // the PC firewall dropped the first hello; the second one is answered
  const urls = [];
  const bridge = createBridge({ fetchFn: async (u) => { urls.push(u); if (!answer) throw new TypeError('Failed to fetch'); return answer; },
    storage: memStore(), permissions: { query: async () => ({ state: 'granted' }) } });
  const host = resolveDomeHost({ manifest: async () => ({ images: [], videos: [] }) });
  host.setBridge(bridge);
  bridge.set({ url: PC, token: TOKEN }, 'live');
  assert.equal(await bridge.connect(), 'unreached', 'the first check found no answer');
  assert.equal(host.cut.resolve('https://hypnotube.com/video/x-113466.html'), null, 'off: no address for the video yet');
  answer = res(200, { app: 'ccp', version: '7.4.7' });
  await host.cut.ready();
  assert.equal(bridge.state, 'on', 'ready() asked the PC again (it used to wait on nothing and stay unreached)');
  assert.equal(urls.length, 2);
  assert.ok(String(host.cut.resolve('https://hypnotube.com/video/x-113466.html')).startsWith('https://192.168.1.50:47820/__cut/resolve?id=113466'));
});

test('ready() with no bridge attached, or a pairing the browser may not ask unpressed, ends at once and asks nothing', async () => {
  const host = resolveDomeHost({ manifest: async () => ({ images: [], videos: [] }) });
  assert.equal(await host.cut.ready(), 'none');
  let calls = 0;
  const bridge = createBridge({ fetchFn: async () => { calls++; throw new TypeError('Failed to fetch'); }, storage: memStore(),
    permissions: { query: async () => ({ state: 'prompt' }) } });
  host.setBridge(bridge);
  bridge.set({ url: PC, token: TOKEN }, 'live');
  assert.equal(await host.cut.ready(), 'paired', 'the browser wants a press: nothing is fetched from inside VR');
  assert.equal(calls, 0);
  // the kit never goes through ensure (its own routes resolve videos)
  const kit = resolveDomeHost(null, { fetchImpl: async () => res(200, {}) });
  assert.equal(await kit.cut.ready(), undefined);
});

function listenRig(storage, clock) {
  const house = createHouse({ storage: memStore() });
  const xr = fakeXr(); xr.presenting = false;
  const log = [];
  const btn = { text: null, set(t) { this.text = t; } };
  const actions = {
    toDoors: () => log.push('doors'), enterDrift: async () => log.push('drift'),
    openPicker: async (kind, choice) => { log.push('picker:' + kind + ':' + JSON.stringify(choice)); house.go('doors', { picker: kind, ...choice }); return true; },
    playId: (id) => { log.push('play:' + id); return true; }, stop: () => log.push('stop'), bridge: () => log.push('bridge'),
  };
  const l = installListen({ house, xr, storage, actions, button: btn, now: () => clock.t });
  return { l, xr, log, btn };
}
const tick = () => new Promise((r) => setTimeout(r, 0));

test('a pick sent from the PC survives a page load before the Enter press, and lands once', async () => {
  const storage = memStore();
  const clock = { t: NOW };
  const a = listenRig(storage, clock);
  a.l.onIntent(readIntent(SESSION), { first: true });
  assert.equal(a.btn.text, enterLabel(readIntent(SESSION)));
  a.l.dispose();   // the page loads again (a black window, a second Enter VR): memory is gone
  clock.t += 60000;
  const b = listenRig(storage, clock);
  const back = b.l.restore();
  assert.equal(back && back.id, SESSION.id, 'the pick is armed again on the new page');
  assert.equal(b.btn.text, enterLabel(readIntent(SESSION)), 'the Enter button names it again');
  b.xr.presenting = true; b.xr.emit('start'); await tick();
  assert.deepEqual(b.log, ['picker:session:{"session":"plain"}', 'play:113466'], 'the one press lands the sent video, not the picker alone');
  // landed: a further load has nothing to take
  const c = listenRig(storage, clock);
  assert.equal(c.l.restore(), null);
  assert.equal(b.l.stats().restored, 1);
});

test('the kept pick keeps its first time: ten minutes after it armed it is dropped, however often the page loads', () => {
  const storage = memStore();
  const clock = { t: NOW };
  const intent = readIntent({ ...SESSION, at: 'not a date' });   // an unreadable time: only the page's own clock limits it
  listenRig(storage, clock).l.onIntent(intent, { first: true });
  for (let i = 0; i < 3; i++) { clock.t += 3 * 60000; assert.ok(listenRig(storage, clock).l.restore(), 'load ' + (i + 1)); }
  clock.t += 2 * 60000;   // eleven minutes since it first armed
  assert.equal(listenRig(storage, clock).l.restore(), null);
});

test('a stop, a pick that lands inside the headset, or a stale intent leaves nothing to restore', () => {
  const clock = { t: NOW };
  let storage = memStore();
  const a = listenRig(storage, clock);
  a.l.onIntent(readIntent(SESSION), { first: true });
  a.l.onIntent(readIntent({ id: 'stop1', mode: 'stop', reason: 'panic' }), { first: false });
  assert.deepEqual(a.log, ['stop']);
  assert.equal(listenRig(storage, clock).l.restore(), null, 'a stop drops the waiting pick for good');

  storage = memStore();
  const b = listenRig(storage, clock);
  b.l.onIntent(readIntent(SESSION), { first: true });
  b.xr.presenting = true;
  b.l.onIntent(readIntent({ ...SESSION, id: 'mmxjnewer1' }), { first: false });   // a newer pick, heard inside VR: lands now
  assert.equal(listenRig(storage, clock).l.restore(), null);

  storage = memStore();
  storage.setItem(ARMED.key, JSON.stringify({ it: { ...SESSION, at: at(11) }, at: NOW }));
  assert.equal(listenRig(storage, clock).l.restore(), null, 'the website\'s own ten minutes still count');
  storage.setItem(ARMED.key, JSON.stringify({ it: { id: 'x', mode: 'stop' }, at: NOW }));
  assert.equal(listenRig(storage, clock).l.restore(), null, 'a stop is never replayed');
  storage.setItem(ARMED.key, '{not json');
  assert.equal(listenRig(storage, clock).l.restore(), null);
});
