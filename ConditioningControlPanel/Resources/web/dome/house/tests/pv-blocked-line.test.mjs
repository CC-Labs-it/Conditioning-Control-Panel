// Preview bug 2, the network half (12 Dec 2026, ccp-bugs #1861; owner's pick A): with Windows marking the home Wi-Fi
// Public, the firewall drops the headset's requests to the CCP app and the page said "open the CCP app" while the app
// was open. A failed fetch cannot say why, but one state is clear: the website says the account's CCP app runs, the
// headset trusts the PC's certificate, and the PC still does not answer. Only there the page adds one sentence that
// names the Windows network setting and Windows Firewall, on the flat page and on the in-VR load card.
import test from 'node:test';
import assert from 'node:assert/strict';
import { lobbyView, installBridgeDoor, BRIDGE_COPY, LOBBY, LOST_BLOCKED } from '../bridgeDoor.js';
import { readIntent } from '../remote.js';
import { createBridge, BLOCKED_LINE } from '../../core/bridge.js';
import { resolveDomeHost, cutRoutes } from '../../core/webhost.js';
import { COPY, failLines } from '../../cut/stream/panels.js';
import { memStore, fakeXr } from './fakes.mjs';
import { textPx } from '../../../dtrh/engine/xr/ui/theme.js';
import { fontOf } from '../../../dtrh/engine/xr/ui/draw.js';

const TOKEN = 'L'.repeat(43);
const PC = 'https://192.168.1.50:47820/';
const LIVE = { url: PC, token: TOKEN };
const PLAY = readIntent({ id: 'abc12345', mode: 'play', track: '107110', title: 'Pink haze', difficulty: 'medium', gentle: false, bridge: LIVE });
const QUEST = { id: 'quest', engine: 'chromium', pc: false };

test('the sentence: plain, names Windows, the Wi-Fi network, Private, Windows Firewall and the CCP app; no dash, no exclamation mark, no "it"', () => {
  assert.equal(BRIDGE_COPY.blocked, BLOCKED_LINE);
  assert.equal(COPY.blocked, BLOCKED_LINE, 'the same words inside VR');
  for (const w of ['CCP app', 'Windows', 'Wi-Fi network', 'Private', 'Windows Firewall']) assert.ok(BLOCKED_LINE.includes(w), w);
  assert.ok(!/[–—!]/.test(BLOCKED_LINE));
  assert.ok(!/\bit\b/i.test(BLOCKED_LINE), 'names the thing');
  assert.equal((BLOCKED_LINE.match(/\./g) || []).length, 1, 'one sentence');
  assert.ok(LOST_BLOCKED.includes(BLOCKED_LINE) && !/open on your PC/.test(LOST_BLOCKED), 'with a pick: no "check that the CCP app is open"');
});

test('only in that state: live known, unreached, certificate trusted', () => {
  const k = { live: 'known', asked: true, perm: 'granted' };
  assert.equal(lobbyView({ ...k, bridge: 'unreached', trusted: true }).line, BRIDGE_COPY.lostHome + ' ' + BLOCKED_LINE);
  assert.equal(lobbyView({ ...k, pick: PLAY, bridge: 'unreached', trusted: true }).line, LOST_BLOCKED);
  assert.equal(lobbyView({ ...k, pick: PLAY, bridge: 'unreached', trusted: true }).gate, 'connect', 'the press still tries again');
  // no website word that the app runs: the old lost line, unchanged
  for (const live of ['none', 'unknown']) assert.equal(lobbyView({ ...k, live, pick: PLAY, bridge: 'unreached', trusted: true }).line, BRIDGE_COPY.lost, live);
  // the certificate not trusted yet, the app answering, a restart, something else answering: no Windows sentence
  for (const v of [{ bridge: 'unreached', trusted: false }, { bridge: 'on' }, { bridge: 'refused' }, { bridge: 'wrong' }, { bridge: 'trying' },
    { bridge: 'unreached', trusted: true, perm: 'denied' }]) {
    for (const pick of [null, PLAY]) {
      const line = lobbyView({ ...k, ...v, pick }).line || '';
      assert.ok(!line.includes(BLOCKED_LINE), JSON.stringify(v) + (pick ? ' with a pick' : ''));
    }
  }
});

test('the door says blocked only after the live bridge, a trusted certificate and no answer; the VR load card reads the same', async () => {
  const storage = memStore();
  storage.setItem(LOBBY.askedKey, '1');
  storage.setItem(LOBBY.trustKey, JSON.stringify({ 'https://192.168.1.50:47820': Date.now() }));
  let answer = null;
  const bridge = createBridge({ fetchFn: async () => { if (!answer) throw new TypeError('Failed to fetch'); return answer; }, storage,
    permissions: { query: async () => ({ state: 'granted' }) } });
  const xr = fakeXr(); xr.presenting = false;
  const door = installBridgeDoor({ bridge, base: 'site', xr, doc: null, loc: null, storage, win: null, browser: QUEST });
  const host = resolveDomeHost({ manifest: async () => ({ images: [], videos: [] }) });
  host.setBridge(bridge);
  assert.equal(host.cut.blocked(), false, 'no probe yet');
  host.setBlocked(() => door.blocked());
  assert.equal(door.blocked(), false, 'nothing heard from the website yet');
  await door.live(LIVE);
  assert.equal(bridge.state, 'unreached');
  assert.equal(door.blocked(), true);
  assert.equal(host.cut.blocked(), true, 'the in-VR card sees the same state');
  answer = { ok: true, status: 200, json: async () => ({ app: 'ccp' }), headers: { get: () => null } };
  await bridge.connect();
  assert.equal(bridge.state, 'on');
  assert.equal(door.blocked(), false, 'the PC answered');
  await door.live(null);
  assert.equal(door.blocked(), false, 'the CCP app stopped');
  host.setBlocked(() => { throw new Error('x'); });
  assert.equal(host.cut.blocked(), false, 'a probe that throws reads as not blocked');
  assert.equal(cutRoutes('kit', null).blocked(), false, 'the kit never says it');
  door.dispose();
});

test('the in-VR load card shows the whole sentence at a readable size', () => {
  const kit = { textPx, fontOf };   // the headset kit's real sizes
  const measure = { font: '', measureText(s) { const p = Number((/(\d+)px/.exec(this.font) || [0, 10])[1]); return { width: Array.from(String(s)).length * p * 0.55 }; } };
  const f = failLines(kit, measure, COPY.blocked, 1800 - 56 * 2);
  assert.equal(f.lines.join(' '), COPY.blocked, 'nothing cut');
  assert.ok(f.px >= textPx('body'), 'never under the body size');
});
