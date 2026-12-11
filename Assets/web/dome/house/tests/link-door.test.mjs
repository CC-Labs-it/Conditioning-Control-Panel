// Lane LINKDOOR (owner 2026-12-10, "a button over the two doors to link the VR and show the code"): the remote says
// whether the headset is linked and listens again after a typed-code sign-in; the flow is the website's own typed-code
// sign-in (POST /api/auth/pair/code, POST /api/auth/pair/poll with the same secret); the doors carry the button or a
// quiet mark in a band of their own; the code card shows the code, its time, renews it, and says linked.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as kit from '../../../dtrh/engine/xr/ui/index.js';
import { createRemote } from '../remote.js';
import { createLinkFlow, LINK_COPY, PAIR, codeGroups, clockOf, liveRecord, recordFromStart } from '../link.js';
import { mountDoors } from '../doors.js';
import { mountLinkPanel, stateWords } from '../linkPanel.js';
import { lobbyView, BRIDGE_COPY } from '../bridgeDoor.js';
import { standInYLine } from '../yline.js';
import { THREE, stubCanvas, screenTextsOf, press, fakeXr, memStore } from './fakes.mjs';

/** A clock and timers the test moves by hand. */
function clock(t0 = 1_000_000) {
  let t = t0, seq = 0;
  const q = new Map();
  return {
    now: () => t,
    setTimer: (fn, ms) => { const id = ++seq; q.set(id, { at: t + Math.max(0, ms | 0), fn }); return id; },
    clearTimer: (id) => q.delete(id),
    async advance(ms) {
      const end = t + ms;
      for (;;) {
        let next = null;
        for (const [id, e] of q) if (e.at <= end && (!next || e.at < next[1].at)) next = [id, e];
        if (!next) break;
        q.delete(next[0]); t = next[1].at;
        next[1].fn();
        for (let i = 0; i < 8; i++) await Promise.resolve();
      }
      t = end;
      for (let i = 0; i < 8; i++) await Promise.resolve();
    },
    pending: () => q.size,
  };
}
const reply = (status, body) => ({ status, ok: status >= 200 && status < 300, json: async () => body, headers: { get: () => null } });

/** The website's two routes as the stand-in plays them: a code per secret, a claim by code, one redemption. */
function site({ ttl = 600, limit = false } = {}) {
  const codes = new Map();   // code -> { secret, claimed }
  const calls = [];
  let n = 0;
  const fetchFn = async (url, o = {}) => {
    const body = o.body ? JSON.parse(o.body) : null;
    calls.push({ url, body });
    if (url === '/api/auth/pair/code') {
      if (limit) return reply(429, { error: 'rate_limited', retry_after: 30 });
      if (!/^[a-f0-9]{64}$/.test(body && body.secret)) return reply(400, { error: 'invalid_request' });
      const code = ['ABCD2345', 'EFGH6789', 'JKMN2345', 'PQRS6789'][n++ % 4];
      codes.set(code, { secret: body.secret, claimed: false });
      return reply(200, { code, expires_in: ttl });
    }
    if (url === '/api/auth/pair/poll') {
      for (const [code, c] of codes) if (c.secret === body.secret && c.claimed) { codes.delete(code); return reply(200, { status: 'ok', next: '/dashboard' }); }
      return reply(200, { status: 'pending' });
    }
    return reply(404, {});
  };
  return { fetchFn, calls, claim: (code) => { const c = codes.get(code); if (c) c.claimed = true; return !!c; }, codes };
}

function flow(s, c, { storage = memStore() } = {}) {
  const seen = [];
  let linked = 0;
  let bytes = 0;
  const f = createLinkFlow({ fetchFn: s.fetchFn, storage, now: c.now, setTimer: c.setTimer, clearTimer: c.clearTimer,
    randomBytes: (k) => Uint8Array.from({ length: k }, (_, i) => (i * 7 + ++bytes) & 255), onChange: (v) => seen.push(v), onLinked: () => { linked++; } });
  return { f, seen, storage, linked: () => linked };
}

// ---------------------------------------------------------------- the remote ------------------------------------
test('the remote says linked on its first answer, signed-out on a 401, and listens again after revive()', async () => {
  const c = clock();
  let signedIn = true;
  const statuses = [];
  const fetchFn = async (url) => (signedIn ? reply(200, { intent: null, bridge: null }) : reply(401, { error: 'signed_out' }));
  const r = createRemote({ fetchFn, storage: memStore(), setTimer: c.setTimer, clearTimer: c.clearTimer, now: c.now, onStatus: (s) => statuses.push(s) });
  assert.equal(r.status, 'unknown');
  r.start();
  await c.advance(10);
  assert.equal(r.status, 'linked');
  signedIn = false;
  await c.advance(2500);
  assert.equal(r.status, 'signed-out');
  assert.equal(r.dead, 'signed-out');
  const polls = r.stats().polls;
  await c.advance(20000);
  assert.equal(r.stats().polls, polls, 'a dead remote asks nothing');
  signedIn = true;
  assert.equal(r.revive(), true);
  await c.advance(10);
  assert.equal(r.status, 'linked');
  assert.equal(r.dead, null);
  assert.ok(r.stats().polls > polls, 'polling again');
  assert.deepEqual(statuses, ['linked', 'signed-out', 'unknown', 'linked']);
  assert.equal(r.revive(), false, 'a live remote is not revived twice');
  r.stop();
});

test('a 404 (no routes on this host) is no-routes, never the link button', async () => {
  const c = clock();
  const r = createRemote({ fetchFn: async () => reply(404, {}), storage: memStore(), setTimer: c.setTimer, clearTimer: c.clearTimer, now: c.now });
  r.start();
  await c.advance(10);
  assert.equal(r.status, 'no-routes');
});

// ---------------------------------------------------------------- the flow --------------------------------------
test('pure helpers: the two groups, the clock, the website record rules', () => {
  assert.deepEqual(codeGroups('ABCD2345'), ['ABCD', '2345']);
  assert.equal(clockOf(600000), '10:00');
  assert.equal(clockOf(581001), '9:42');
  assert.equal(clockOf(-5), '0:00');
  const sec = 'a'.repeat(64);
  const rec = recordFromStart(sec, { code: 'ABCD2345', expires_in: 600 }, 1000);
  assert.deepEqual(rec, { secret: sec, code: 'ABCD2345', expiresAt: 601000 });
  assert.equal(recordFromStart(sec, { code: 'abc', expires_in: 600 }, 1000), null);
  assert.equal(recordFromStart(sec, { code: 'ABCD2345' }, 1000), null);
  assert.deepEqual(liveRecord(JSON.stringify(rec), 2000), rec);
  assert.equal(liveRecord(JSON.stringify(rec), 601000), null, 'run out');
  assert.equal(liveRecord('{"secret":"x","code":"ABCD2345","expiresAt":9e15}', 0), null);
  assert.equal(PAIR.storeKey, 'cclabs_pair_code', 'the website card\'s own key: one code per browser');
});

test('open asks the website for a code with a fresh 64-hex secret, keeps it, polls the same secret every 2 s', async () => {
  const s = site(), c = clock();
  const { f, storage } = flow(s, c);
  assert.equal(f.view().phase, 'idle');
  f.open();
  await c.advance(5);
  const v = f.view();
  assert.equal(v.phase, 'showing');
  assert.match(v.code, /^[A-Z0-9]{8}$/);
  assert.deepEqual(v.groups, codeGroups(v.code));
  assert.equal(v.leftMs, 600000);
  const start = s.calls.find((x) => x.url === '/api/auth/pair/code');
  assert.match(start.body.secret, /^[a-f0-9]{64}$/);
  const kept = JSON.parse(storage.getItem(PAIR.storeKey));
  assert.equal(kept.secret, start.body.secret);
  assert.equal(kept.code, v.code);
  const polls0 = s.calls.filter((x) => x.url === '/api/auth/pair/poll').length;
  await c.advance(6000);
  const polls = s.calls.filter((x) => x.url === '/api/auth/pair/poll');
  assert.ok(polls.length - polls0 >= 3, 'about one poll each 2 s');
  assert.ok(polls.every((p) => p.body.secret === start.body.secret), 'the same secret, never the code');
  assert.equal(f.view().leftMs, 594000, 'the clock runs');
  f.dispose();
});

test('the CCP app claims the code: the next poll links, the record goes, onLinked runs once', async () => {
  const s = site(), c = clock();
  const { f, storage, linked } = flow(s, c);
  f.open();
  await c.advance(5);
  assert.ok(s.claim(f.view().code));
  await c.advance(2100);
  assert.equal(f.view().phase, 'linked');
  assert.equal(linked(), 1);
  assert.ok(!storage.getItem(PAIR.storeKey), 'the record is gone');
  const n = s.calls.length;
  await c.advance(20000);
  assert.equal(s.calls.length, n, 'nothing more is asked once linked');
  f.dispose();
});

test('a code that runs out while the card shows is renewed by itself, and the old one still links in its grace', async () => {
  const s = site({ ttl: 60 }), c = clock();
  const { f, linked } = flow(s, c);
  f.open();
  await c.advance(5);
  const first = f.view().code;
  await c.advance(61000);
  const second = f.view().code;
  assert.equal(f.view().phase, 'showing');
  assert.notEqual(second, first, 'a new code');
  assert.equal(f.stats().renewals, 1);
  assert.equal(f.stats().old, true, 'the old secret is still asked');
  s.claim(first);   // typed in the old code's last second
  await c.advance(4100);
  assert.equal(f.view().phase, 'linked');
  assert.equal(linked(), 1);
  f.dispose();
});

test('closed: no renewal and no clock, but a live code is still polled, so a claim after closing links', async () => {
  const s = site({ ttl: 60 }), c = clock();
  const { f, linked } = flow(s, c);
  f.open();
  await c.advance(5);
  const code = f.view().code;
  f.close();
  assert.equal(f.view().open, false);
  s.claim(code);
  await c.advance(2100);
  assert.equal(linked(), 1);
  // a second run: closed and never claimed, the poll stops after the code's life and its grace, nothing renewed
  const s2 = site({ ttl: 60 }), c2 = clock();
  const g = flow(s2, c2);
  g.f.open(); await c2.advance(5); g.f.close();
  await c2.advance(60000 + PAIR.graceMs + 5000);
  const n = s2.calls.length;
  await c2.advance(20000);
  assert.equal(s2.calls.length, n, 'quiet after the grace');
  assert.equal(s2.calls.filter((x) => x.url === '/api/auth/pair/code').length, 1, 'never renewed while closed');
  assert.equal(g.f.view().phase, 'idle');
});

test('a reload resumes the kept code; 429 says too many and tries later; a failure offers Try again', async () => {
  const s = site(), c = clock();
  const storage = memStore();
  const a = flow(s, c, { storage });
  a.f.open(); await c.advance(5);
  const code = a.f.view().code;
  a.f.dispose();
  const b = flow(s, c, { storage });
  b.f.open(); await c.advance(5);
  assert.equal(b.f.view().code, code, 'the same code after a reload');
  assert.equal(s.calls.filter((x) => x.url === '/api/auth/pair/code').length, 1);
  b.f.dispose();

  const lim = site({ limit: true }), c2 = clock();
  const l = flow(lim, c2);
  l.f.open(); await c2.advance(5);
  assert.equal(l.f.view().phase, 'limited');
  assert.equal(stateWords(l.f.view()), LINK_COPY.limited);
  await c2.advance(31000);
  assert.equal(lim.calls.filter((x) => x.url === '/api/auth/pair/code').length, 2, 'asked again after retry_after');
  l.f.dispose();

  const c3 = clock();
  let fail = true;
  const s3 = site();
  const e = flow({ fetchFn: async (u, o) => (fail ? reply(500, { error: 'failed' }) : s3.fetchFn(u, o)) }, c3);
  e.f.open(); await c3.advance(5);
  assert.equal(e.f.view().phase, 'error');
  fail = false;
  e.f.retry(); await c3.advance(5);
  assert.equal(e.f.view().phase, 'showing');
  e.f.dispose();
});

// ---------------------------------------------------------------- the doors' band -------------------------------
function doors() {
  const calls = [];
  const d = mountDoors({ THREE, kit, xr: fakeXr(), field: new THREE.Group(), canvasFn: stubCanvas, yLine: standInYLine(kit, () => {}),
    presets: null, on: { door: (n) => calls.push('door:' + n), link: () => calls.push('link'), nicheOpen: () => calls.push('niche') } });
  for (let i = 0; i < 4; i++) { d.show('doors'); for (let k = 0; k < 40; k++) d.frame(0.05); }
  return { d, calls };
}
const settle = (d) => { for (let k = 0; k < 40; k++) d.frame(0.05); };

test('the doors: no band before the website answered, the button when signed out, a quiet mark when linked', () => {
  const { d, calls } = doors();
  const [p, btn] = d.widget('link');
  assert.equal(d.link, null);
  assert.equal(btn.visible, false);
  press(p, btn);
  assert.deepEqual(calls, [], 'nothing to press before the website answered');
  assert.ok(!screenTextsOf(p).includes(LINK_COPY.button));

  d.setLink('offer'); settle(d);
  assert.equal(btn.visible, true);
  assert.ok(screenTextsOf(p).includes(LINK_COPY.button), 'the button\'s words');
  press(p, btn);
  assert.deepEqual(calls, ['link']);

  d.setLink('linked'); settle(d);
  assert.equal(btn.visible, false);
  const t = screenTextsOf(p);
  assert.ok(t.includes(LINK_COPY.linkedMark) && !t.includes(LINK_COPY.button));
  press(p, btn);
  assert.deepEqual(calls, ['link'], 'the mark is not a button');
  assert.equal(d.state().link, 'linked');
  d.setLink('bogus');
  assert.equal(d.link, null);
});

test('the band sits over the doors, clear of the niche row, and the doors still press', () => {
  const { d, calls } = doors();
  const [, link] = d.widget('link');
  const [, niche] = d.widget('niche');
  const [p, watch] = d.widget('watch');
  assert.ok(link.y >= niche.y + niche.h, 'under the niche row');
  assert.ok(link.y + link.h <= watch.y, 'over the doors');
  assert.ok(Math.abs(link.x + link.w / 2 - p.width / 2) < 1, 'centred');
  press(p, watch);
  assert.deepEqual(calls, ['door:watch']);
  assert.equal(d.widget('drift')[0].height < p.height, true, 'the watch screen keeps its size');
});

// ---------------------------------------------------------------- the code card ---------------------------------
function card() {
  const calls = [];
  const lc = mountLinkPanel({ THREE, kit, xr: fakeXr(), field: new THREE.Group(), canvasFn: stubCanvas,
    on: { back: () => calls.push('back'), retry: () => calls.push('retry') } });
  return { lc, calls };
}
const settleCard = (lc) => { for (let k = 0; k < 40; k++) lc.frame(0.05); };

test('the code card: the title, the line, the code in two groups and its time; back and Try again press', () => {
  const { lc, calls } = card();
  lc.show(true);
  lc.set({ phase: 'showing', open: true, code: 'ABCD2345', groups: ['ABCD', '2345'], leftMs: 581000 });
  settleCard(lc);
  const [p] = lc.widget('back');
  assert.equal(p.name, 'house-link');
  assert.equal(lc.panels().length, 1);
  const t = screenTextsOf(p);
  for (const w of [LINK_COPY.title, 'ABCD', '2345', 'This code works for 9:41, then a new code shows here', LINK_COPY.back]) assert.ok(t.includes(w), 'drawn: ' + w);
  assert.ok(t.join(' ').includes('type this code'), 'the line');
  assert.ok(!t.some((x) => x.includes('\u2026')), 'nothing cut short, the code above all');
  // the widest code there is still comes out whole
  lc.set({ phase: 'showing', open: true, code: 'WWWWMMMM', groups: ['WWWW', 'MMMM'], leftMs: 581000 });
  settleCard(lc);
  const t2 = screenTextsOf(p);
  assert.ok(t2.includes('WWWW') && t2.includes('MMMM'), 'both groups whole');
  assert.equal(lc.state().retry, false);
  press(p, lc.widget('back')[1]);
  assert.deepEqual(calls, ['back']);

  lc.set({ phase: 'error', open: true, code: null, groups: null, leftMs: 0 });
  settleCard(lc);
  assert.equal(lc.state().retry, true);
  assert.ok(screenTextsOf(p).join(' ').includes('Try again'));
  press(p, lc.widget('retry')[1]);
  assert.deepEqual(calls, ['back', 'retry']);

  lc.set({ phase: 'linked', open: true, code: null, groups: null, leftMs: 0 });
  settleCard(lc);
  assert.ok(screenTextsOf(p).join(' ').includes('Linked with the CCP app on your PC'));
  assert.equal(lc.state().time, '', 'no clock once linked');
  lc.show(false);
  assert.equal(lc.panels().length, 0);
  lc.dispose();
});

test('the clock ticking draws only the small time quad, never the card again', () => {
  const { lc } = card();
  lc.show(true);
  lc.set({ phase: 'showing', open: true, code: 'ABCD2345', groups: ['ABCD', '2345'], leftMs: 600000 });
  settleCard(lc);
  const [p] = lc.widget('back');
  const draws = p.draws, own0 = lc.state().own.drawn;
  for (let s = 1; s <= 5; s++) { lc.set({ phase: 'showing', open: true, code: 'ABCD2345', groups: ['ABCD', '2345'], leftMs: 600000 - s * 1000 }); settleCard(lc); }
  assert.equal(p.draws, draws, 'the card itself is not drawn again');
  assert.ok(lc.state().own.drawn - own0 <= 10, 'the small time quad\'s two pictures a second at most');
});

// ---------------------------------------------------------------- the flat line and the words -------------------
test('signed out, the flat page\'s top line leaves the PC out: the link button over the doors says it', () => {
  assert.equal(lobbyView({ base: 'site', live: 'unlinked' }).line, null);
  assert.equal(lobbyView({ base: 'site', live: 'unlinked' }).gate, 'enter');
  assert.equal(lobbyView({ base: 'site', live: 'none' }).line, BRIDGE_COPY.none, 'unchanged when signed in with no CCP app');
});

test('the words follow the copy rules: no em-dash or en-dash, no exclamation mark, the owner\'s button name', () => {
  for (const [k, w] of Object.entries(LINK_COPY)) {
    assert.ok(!/[–—!]/.test(w), k);
  }
  assert.equal(LINK_COPY.button, 'Link with the CCP app');
  assert.equal(LINK_COPY.line, 'On your PC, open the VR page in the CCP app and type this code');
});
