// Lane LISTEN: the house hears the CCP app (remote.js) and moves with the house's own moves (listen.js).
import test from 'node:test';
import assert from 'node:assert/strict';
import { createRemote, readIntent, intentAction, pickWords, sentLine, enterLabel, gentlePlan, retryAfterMs, backoffMs, intentUrl, REMOTE } from '../remote.js';
import { installListen, enterButton } from '../listen.js';
import { createHouse, COPY } from '../contract.js';
import { memStore, fakeXr } from './fakes.mjs';

const res = (status, body, headers = {}) => ({ status, ok: status >= 200 && status < 300, json: async () => body, headers: { get: (k) => headers[k.toLowerCase()] ?? null } });
/** Fake timers: run() fires the next one due and answers its delay. */
function timers() {
  const q = [];
  return {
    q,
    setTimer: (fn, ms) => { const h = { fn, ms }; q.push(h); return h; },
    clearTimer: (h) => { const i = q.indexOf(h); if (i >= 0) q.splice(i, 1); },
    async run(kind) { const i = q.findIndex((h) => kind == null || (kind === 'beat' ? h.ms === REMOTE.beatMs : h.ms !== REMOTE.beatMs)); const h = q.splice(i, 1)[0]; await h.fn(); await new Promise((r) => setTimeout(r, 0)); return h.ms; },
    polls: () => q.filter((h) => h.ms !== REMOTE.beatMs).map((h) => h.ms),
  };
}
function rig(answers, { storage = memStore(), state = { state: 'idle', where: 'doors' } } = {}) {
  const calls = [];
  const got = [];
  const t = timers();
  const fetchFn = async (url, o = {}) => {
    calls.push({ url, method: o.method || 'GET', body: o.body ? JSON.parse(o.body) : null, credentials: o.credentials });
    if (url.startsWith('/api/vr/headset')) return res(200, { ok: true });
    const a = answers.shift();
    if (a instanceof Error) throw a;
    return a || res(200, { intent: null });
  };
  const r = createRemote({ fetchFn, storage, setTimer: t.setTimer, clearTimer: t.clearTimer, getState: () => state, onIntent: (it, o) => got.push([it, o]) });
  return { r, t, calls, got, storage, state };
}
const polls = (calls) => calls.filter((c) => c.url.startsWith('/api/vr/intent')).map((c) => c.url);

test('polls in order: no after at first, then the last id seen, kept in storage, sent with the cookies', async () => {
  const x = rig([res(200, { intent: { id: 'a1', mode: 'drift', gentle: false } }), res(200, { intent: { id: 'a1', mode: 'drift', gentle: false } }),
    res(200, { intent: { id: 'a2', mode: 'play', track: '113466', difficulty: 'hard', gentle: true } })]);
  x.r.start();
  await x.t.run('poll'); await x.t.run('poll'); await x.t.run('poll');
  assert.deepEqual(polls(x.calls), ['/api/vr/intent', '/api/vr/intent?after=a1', '/api/vr/intent?after=a1']);
  assert.equal(x.calls[0].credentials, 'same-origin');
  assert.deepEqual(x.got.map(([it, o]) => [it.id, o.first]), [['a1', true], ['a2', false]], 'the same id twice is heard once');
  assert.equal(x.storage.getItem(REMOTE.lastKey), 'a2');
  const y = rig([], { storage: x.storage });
  y.r.start();
  await y.t.run('poll');
  assert.equal(polls(y.calls)[0], '/api/vr/intent?after=a2', 'a new page starts after the stored id');
  assert.equal(intentUrl('a b'), '/api/vr/intent?after=a%20b');
});

test('backs off: 429 waits its retry_after, errors double up to 30 s, an answer brings back 2 s', async () => {
  const boom = new Error('offline');
  const x = rig([res(429, { error: 'rate_limited', retry_after: 7 }), boom, boom, boom, boom, boom, res(500, {}), res(200, { intent: null })]);
  x.r.start();
  const waits = [];
  for (let i = 0; i < 8; i++) { await x.t.run('poll'); waits.push(x.t.polls()[0]); }
  assert.deepEqual(waits, [7000, 4000, 8000, 16000, 30000, 30000, 30000, 2000]);
  assert.equal(retryAfterMs(null, '3'), 3000);
  assert.equal(retryAfterMs({ retry_after: 999 }, null), 30000);
  assert.equal(backoffMs(0), 2000);
});

test('404 (no routes on this host) and 401 (signed out) stop the polling and the heartbeat for good', async () => {
  for (const [status, why] of [[404, 'no-routes'], [401, 'signed-out']]) {
    const x = rig([res(status, { error: 'signed_out' })]);
    x.r.start();
    await x.t.run('poll');
    assert.equal(x.r.dead, why);
    assert.equal(x.t.q.length, 0, 'no timer is left');
    x.r.nudge();
    assert.equal(x.calls.filter((c) => c.method === 'POST').length, 1, 'only the first heartbeat went out');
  }
});

test('the heartbeat posts state and place at start, every 5 s, and at once on a change only', async () => {
  const x = rig([]);
  x.r.start();
  await new Promise((r) => setTimeout(r, 0));
  const beats = () => x.calls.filter((c) => c.method === 'POST').map((c) => c.body);
  assert.deepEqual(beats(), [{ state: 'idle', where: 'doors' }]);
  x.r.nudge();
  assert.equal(beats().length, 1, 'no change, no extra heartbeat');
  x.state.state = 'inside'; x.state.where = 'play';
  x.r.nudge();
  await new Promise((r) => setTimeout(r, 0));
  assert.deepEqual(beats()[1], { state: 'inside', where: 'play' });
  assert.equal(await x.t.run('beat'), REMOTE.beatMs);
  assert.equal(beats().length, 3);
  x.r.stop();
  assert.equal(x.t.q.length, 0);
});

test('an intent is read field by field', () => {
  assert.equal(readIntent({ id: 'x', mode: 'play', track: 'abc', gentle: true }), null, 'a track is digits only');
  assert.equal(readIntent({ id: 'x', mode: 'dance' }), null);
  const s = readIntent({ id: 9, mode: 'session', track: '42', show: 'weird', title: ' a\u0007b  ', niche: 'Bad Niche', gentle: 'yes' });
  assert.deepEqual(s, { id: '9', mode: 'session', gentle: false, at: null, track: '42', title: 'a b', show: 'plain' });
  assert.equal(readIntent({ id: 'p', mode: 'play', track: '1' }).difficulty, 'medium');
  assert.deepEqual(readIntent({ id: 's', mode: 'stop', reason: 'panic' }), { id: 's', mode: 'stop', gentle: false, at: null, reason: 'panic' });
  assert.equal(readIntent({ id: 'd', mode: 'drift', niche: 'goon' }).niche, 'goon');
});

test('flat page arms the enter button, inside the headset moves, a stop waiting at page open stops nothing', () => {
  const play = readIntent({ id: '1', mode: 'play', track: '5', gentle: false });
  const stop = readIntent({ id: '2', mode: 'stop' });
  assert.equal(intentAction(play, { inside: false }), 'arm');
  assert.equal(intentAction(play, { inside: true }), 'go');
  assert.equal(intentAction(stop, { inside: true, first: true }), 'note');
  assert.equal(intentAction(stop, { inside: false, first: false }), 'stop');
});

test('the words name the pick: mode, title, difficulty or show, and come from COPY', () => {
  const p = readIntent({ id: '1', mode: 'play', track: '5', title: 'Bubble Pop', difficulty: 'easy' });
  assert.equal(sentLine(p), 'the CCP app sent: Play, Bubble Pop, easy');
  assert.equal(enterLabel(p), 'Enter VR: Play, Bubble Pop, easy');
  assert.equal(pickWords(readIntent({ id: '2', mode: 'session', track: '7', show: 'deeper' })), 'A session, catalogue video 7, with the Deeper show');
  assert.equal(pickWords(readIntent({ id: '3', mode: 'drift' }), { nicheName: 'Goon' }), 'Drift, Goon');
  assert.ok(pickWords(readIntent({ id: '4', mode: 'play', track: '1', title: 'x'.repeat(120) })).length < 80);
  assert.ok(!/[–—!]/.test(JSON.stringify(COPY.remote)));
});

test('Gentle Visuals lowers the motion setting and gives back only what the PC lowered', () => {
  assert.deepEqual(gentlePlan(true, 'full', false), { set: 'low', lowered: true });
  assert.deepEqual(gentlePlan(true, 'low', false), { set: null, lowered: false }, 'a low the player chose is theirs');
  assert.deepEqual(gentlePlan(false, 'low', true), { set: 'full', lowered: false });
  assert.deepEqual(gentlePlan(false, 'low', false), { set: null, lowered: false });
});

// ---- listen.js: the moves ----------------------------------------------------------------------------------------
function listenRig({ presenting = true } = {}) {
  const house = createHouse({ storage: memStore() });
  const xr = fakeXr(); xr.presenting = presenting;
  const log = [];
  const motion = { level: 'full', set(l, by) { this.level = l; log.push('motion:' + l + ':' + by); } };
  const presets = { list: () => [{ id: 'goon', name: 'Goon' }], pick: (id, by) => log.push('niche:' + id + ':' + by) };
  const btn = { text: undefined, set(t) { this.text = t; log.push('button:' + t); } };
  const line = { say: (t) => log.push('line:' + t) };
  let found = true;
  const actions = {
    toDoors: () => log.push('doors'), enterDrift: async () => { log.push('drift'); house.go('drift'); },
    openPicker: async (kind, choice) => { log.push('picker:' + kind + ':' + JSON.stringify(choice)); house.go('doors', { picker: kind, ...choice }); return true; },
    playId: (id) => { log.push('play:' + id); return found; }, stop: (why) => log.push('stop:' + why),
  };
  const moments = [];
  house.on('moment', (e) => moments.push(e.name));
  const l = installListen({ house, xr, presets, motion, storage: memStore(), actions, line, button: btn });
  return { house, xr, log, l, btn, motion, moments, notFound: () => { found = false; } };
}
const tick = () => new Promise((r) => setTimeout(r, 0));

test('inside the headset: a pick goes through the picker with its choice and starts that video, with a line', async () => {
  const x = listenRig();
  x.l.onIntent(readIntent({ id: '1', mode: 'play', track: '113466', title: 'Pop', difficulty: 'hard', niche: 'goon', gentle: true }), { first: false });
  await tick();
  assert.deepEqual(x.log, ['motion:low:ccp', 'niche:goon:ccp', 'line:the CCP app sent: Play, Pop, hard', 'picker:play:{"difficulty":"hard"}', 'play:113466']);
  assert.equal(x.house.difficulty, 'hard');
  assert.deepEqual(x.moments, ['doors-filled'], 'a first-timer still gets card 1 where they landed');
});

test('a video this headset lacks leaves the picker open and says so', async () => {
  const x = listenRig();
  x.notFound();
  x.l.onIntent(readIntent({ id: '1', mode: 'session', track: '9', title: 'Gone', show: 'deeper' }), {});
  await tick();
  assert.equal(x.log.at(-1), 'line:' + COPY.remote.missing.replace('{title}', 'Gone'));
  assert.equal(x.house.session, 'deeper');
});

test('the flat page only renames the enter button; the press into VR lands the pick; a stop drops it', async () => {
  const x = listenRig({ presenting: false });
  x.l.onIntent(readIntent({ id: '1', mode: 'drift', niche: 'goon' }), {});
  assert.equal(x.btn.text, 'Enter VR: Drift, Goon');
  assert.ok(!x.log.includes('drift'), 'no move before the press');
  x.xr.presenting = true;
  x.xr.emit('start');
  await tick();
  assert.ok(x.log.includes('drift'));
  assert.equal(x.l.pending, null);
  const y = listenRig({ presenting: false });
  y.l.onIntent(readIntent({ id: '1', mode: 'play', track: '3' }), {});
  y.l.onIntent(readIntent({ id: '2', mode: 'stop', reason: 'panic' }), { first: false });
  assert.equal(y.l.pending, null);
  assert.equal(y.btn.text, null);
  assert.ok(y.log.includes('stop:panic'));
});

test('stop works from every place and while paused, and cancels a pick still on its way', async () => {
  for (const where of ['doors', 'drift', 'session', 'play']) {
    const x = listenRig();
    x.house.go(where);
    x.house.pause('card'); x.house.pause('options');
    x.l.onIntent(readIntent({ id: 's', mode: 'stop', reason: 'lockdown' }), { first: false });
    assert.ok(x.log.includes('stop:lockdown'), where);
  }
  const x = listenRig();
  x.l.onIntent(readIntent({ id: '1', mode: 'play', track: '3' }), {});
  x.l.onIntent(readIntent({ id: '2', mode: 'stop' }), {});
  await tick();
  assert.ok(!x.log.some((s) => s.startsWith('play:')), 'the pick on its way does not start after the stop');
});

test('the enter button keeps the session word while inside', () => {
  const el = { textContent: 'Enter VR' };
  let inside = false;
  const b = enterButton({ doc: { getElementById: () => el }, presenting: () => inside });
  b.set('Enter VR: Play, x, easy');
  assert.equal(el.textContent, 'Enter VR: Play, x, easy');
  inside = true; b.set(null);
  assert.equal(el.textContent, 'Enter VR: Play, x, easy');
  inside = false; b.set(null);
  assert.equal(el.textContent, 'Enter VR');
});
